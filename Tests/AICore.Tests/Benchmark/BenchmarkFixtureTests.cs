namespace AICore.Tests.Benchmark;

[TestClass]
public sealed class BenchmarkFixtureTests(TestContext context)
{
    [TestMethod]
    public void HistoricalLegacyRevisionMatchesOnlyTheSameConcreteCatalog()
    {
        var catalog = new ClothingCatalogRevisionDto("recorded-index", 4);
        var recorded = new ChatRuntimeRevisionDto(ClothingSearchModule.ModuleId, "OpenAI", "Synthetic", "example", false, null, null, 30)
        {
            Catalog = catalog,
            PromptSha256 = new string('A', 64)
        };
        var current = recorded with { CatalogIndexName = SeedGenerator.ClothingIndexName };

        Assert.IsTrue(BenchmarkRunSnapshot.SameLegacyRevision(recorded, current));
        Assert.IsTrue(BenchmarkRunSnapshot.SameLegacyRevision(current, recorded));
        Assert.IsFalse(BenchmarkRunSnapshot.SameLegacyRevision(recorded, current with { Catalog = catalog with { IndexUuid = "another-index" } }));
        Assert.IsFalse(BenchmarkRunSnapshot.SameLegacyRevision(recorded, current with { Catalog = catalog with { MaximumSequenceNumber = 5 } }));
        Assert.IsFalse(BenchmarkRunSnapshot.SameLegacyRevision(recorded, current with { CatalogIndexName = SeedGenerator.DevelopmentIndexName }));
        Assert.IsFalse(BenchmarkRunSnapshot.SameLegacyRevision(recorded, current with { PromptSha256 = new string('B', 64) }));

        var active = new ActiveModuleDto(ClothingSearchModule.ModuleId, "Synthetic", "example") { RuntimeRevision = current };
        AICore.Benchmark.Execution.BenchmarkRunner.EnsureCatalogMatches(null, active);
        var exception = Assert.ThrowsExactly<BenchmarkRunException>(() =>
            AICore.Benchmark.Execution.BenchmarkRunner.EnsureCatalogMatches(null, active with { RuntimeRevision = recorded }));
        Assert.AreEqual(BenchmarkError.TargetChanged, exception.Error);
    }

    [TestMethod]
    [DataRow("clothing-search-v2", 40, 40, 0)]
    [DataRow("session-dialogue-v2", 12, 48, 3)]
    public async Task ValidatesEveryExpectedFamilyAndSkuAgainstThePinnedCatalog(string profile, int cases, int turns, int pages)
    {
        var scenario = await new BenchmarkScenarioLoader().LoadAsync(profile, context.CancellationToken);
        var seed = AdvancedClothingSeed.Generate(CatalogSeedProfile.Benchmark, context.CancellationToken);
        Assert.AreEqual(new BenchmarkCatalogDto(SeedGenerator.BenchmarkIndexName, seed.Products.Count - 1, seed.Revision), scenario.Catalog);
        Assert.HasCount(cases, scenario.Cases);
        var messages = scenario.Cases.SelectMany(item => item.Turns ?? []).ToArray();
        Assert.HasCount(turns, messages);
        Assert.AreEqual(pages, messages.Count(item => item.IsPageRequest));
        foreach (var turn in messages)
        {
            if (turn.Expected is not { Criteria: { } criteria, Products: { } expected })
            {
                continue;
            }

            var matches = Search(seed.Products, criteria);
            Assert.AreEqual((long)matches.Length, turn.Expected.Total, turn.Prompt);
            var page = matches.Skip(turn.Expected.Offset).Take(BenchmarkLimits.MaxResultPageSize).ToArray();
            CollectionAssert.AreEqual(expected.Select(item => item.Id).ToArray(), page.Select(item => item.Family.ProductId).ToArray(), turn.Prompt);
            foreach (var (fixture, match) in expected.Zip(page))
            {
                CollectionAssert.AreEqual(fixture.Skus, match.Offsets.Select(offset => match.Family.Variants[offset].Sku).ToArray(), turn.Prompt);
            }
        }
    }

    [TestMethod]
    public async Task SeparatesTypedCriteriaVariantAndRankingFailuresAndLeavesMalformedAnswersUnscored()
    {
        var scenario = await new BenchmarkScenarioLoader().LoadAsync("clothing-search-v2", context.CancellationToken);
        var fixture = scenario.Cases.Single(item => item.Id == "nested-eligible-price").Turns?.Single();
        Assert.IsNotNull(fixture?.Expected.Criteria);
        var expected = fixture.Expected;
        var criteria = expected.Criteria;
        var seed = AdvancedClothingSeed.Generate(CatalogSeedProfile.Benchmark, context.CancellationToken);
        var products = Search(seed.Products, criteria).Take(10).Select(match => new ClothingSearchProductDto(match.Family.ProductId,
            match.Family.ProductName, match.Family.Brand, match.Family.Rating, match.Family.ReviewCount,
            match.Offsets.Select(offset => match.Family.Variants[offset]).Select(variant => new ClothingSearchVariantDto(variant.Sku,
                variant.Color, variant.Size, variant.Price, variant.OriginalPrice, variant.Currency, variant.StockQuantity,
                variant.Availability, variant.IsOnSale)).ToArray())).ToArray();
        var page = new ClothingSearchPageDto(criteria, new ClothingCatalogRevisionDto("synthetic-index", 99), products, expected.Total.GetValueOrDefault(), 0, 10);
        var response = new ChatResponseDto("Synthetic results") { ClothingSearch = page };
        Assert.AreEqual(true, AdvancedClothingEvaluator.Evaluate(expected, null, response, null, null)?.Correct);
        var reversed = response with { ClothingSearch = page with { Products = products.Reverse().ToArray() } };
        var ranking = AdvancedClothingEvaluator.Evaluate(expected, null, reversed, null, null);
        Assert.AreEqual(true, ranking?.VariantMatch);
        Assert.AreEqual(false, ranking?.Ranking);

        var changed = page with { Criteria = criteria with { Conditions = criteria.Conditions.Where(item => item.Field != ClothingSearchField.Price).ToArray() } };
        var evaluated = AdvancedClothingEvaluator.Evaluate(expected, null, response with { ClothingSearch = changed }, null, null);
        Assert.AreEqual(false, evaluated?.NumericRange);
        Assert.AreEqual(new BenchmarkConditionDifferenceDto(ClothingSearchField.Price, ExtractionConditionKind.Required), evaluated?.Differences?.Single());
        var wrong = products[0] with { Variants = [] };
        var variants = response with { ClothingSearch = page with { Products = [wrong, .. products.Skip(1)] } };
        Assert.AreEqual(false, AdvancedClothingEvaluator.Evaluate(expected, null, variants, null, null)?.VariantMatch);
        Assert.IsNull(AdvancedClothingEvaluator.Evaluate(expected, null, new ChatResponseDto("Unstructured text"), null, null));
        var futureVersion = JsonSerializer.Deserialize<ClothingSearchPageDto>(JsonSerializer.Serialize(page with { Version = 3 }));
        Assert.IsNotNull(futureVersion);
        Assert.IsNull(AdvancedClothingEvaluator.Evaluate(expected, null, response with { ClothingSearch = futureVersion }, null, null));
    }

    [TestMethod]
    public async Task ReadsLegacyProfilesAndALegacyJournalWithoutDialogueMetadata()
    {
        var token = context.CancellationToken;
        var loader = new BenchmarkScenarioLoader();
        var smoke = await loader.LoadAsync("clothing-smoke", token);
        var extraction = await loader.LoadAsync("clothing-extraction", token);
        Assert.HasCount(6, smoke.Cases);
        Assert.HasCount(6, extraction.Cases);
        Assert.IsNull(smoke.Catalog);
        Assert.IsNull(extraction.Catalog);
        Assert.IsTrue(smoke.Cases.All(item => item.ExpectedIds is not null && item.Turns is null));
        Assert.IsTrue(extraction.Cases.All(item => item.ExpectedExtraction is not null && item.Turns is null));

        using var data = new PrivateSessionTestData();
        var store = new BenchmarkResultStore(new Lazy<LocalDataPaths>(() => data.Paths));
        var id = Guid.NewGuid();
        using var slot = store.AcquireSlot();
        using var lease = store.AcquireRun(id);
        var run = new BenchmarkRunSnapshot(new(id, smoke.Profile.Id, "black-nike-xl", 1), smoke.Fingerprint, DateTimeOffset.UtcNow, 1,
            BenchmarkRunState.Completed, EvaluatorRevision: "clothing-search/3");
        await store.SaveRunAsync(run, token);
        var path = Path.Combine(data.Paths.BenchmarkDirectory, id.ToString("N"), "cases.jsonl");
        await File.WriteAllTextAsync(path, """
            {"sequence":0,"caseId":"black-nike-xl","repetition":1,"warmup":false,"outcome":"started","score":"unscored"}
            {"sequence":0,"caseId":"black-nike-xl","repetition":1,"warmup":false,"outcome":"succeeded","durationMs":10,"score":"correct"}
            """ + "\n", token);
        var saved = await store.ReadRunAsync(id, token);
        Assert.IsNotNull(saved);
        var samples = await store.ReadCasesAsync(id, token);
        var report = BenchmarkReport.Create(saved, samples.Values);
        Assert.AreEqual(1, report.Status.Counts.Correct);
        Assert.IsNull(report.Dialogue);
        Assert.IsNull(report.Status.Plan);
    }

    internal static AdvancedClothingQueryTests.MatchingFamily[] Search(IReadOnlyList<ClothingProductFamily> catalog, ClothingSearchCriteriaDto criteria)
    {
        var fields = criteria.Conditions.ToLookup(condition => ClothingSearchCriteria.IsVariant(condition.Field));
        var priceOrder = criteria.Sort is ClothingSearchSort.Cheapest or ClothingSearchSort.MostExpensive;
        var weight = criteria.Sort == ClothingSearchSort.MostExpensive ? -1 : 1;
        var found = new List<(AdvancedClothingQueryTests.MatchingFamily Match, decimal Rank)>();
        foreach (var family in catalog.Where(family => Eligible(fields[false], family, null)))
        {
            var variants = family.Variants.Select((variant, index) => (Variant: variant, Index: index))
                .Where(item => Eligible(fields[true], family, item.Variant))
                .Select(item => (item.Index, item.Variant, Score: Preferences(fields[true], family, item.Variant)))
                .OrderBy(item => priceOrder ? weight * item.Variant.Price : -item.Score)
                .ThenBy(item => item.Variant.Sku, StringComparer.Ordinal).ToArray();
            if (variants is not [var first, ..])
            {
                continue;
            }

            var rank = criteria.Sort switch
            {
                ClothingSearchSort.BestRated => -family.Rating,
                ClothingSearchSort.Relevance => -(Preferences(fields[false], family, null) + first.Score),
                _ => weight * first.Variant.Price
            };
            found.Add((new AdvancedClothingQueryTests.MatchingFamily(family, variants.Select(item => item.Index).ToArray()), rank));
        }

        return found.OrderBy(item => item.Rank).ThenBy(item => item.Match.Family.ProductId, StringComparer.Ordinal).Select(item => item.Match).ToArray();
    }

    private static bool Eligible(IEnumerable<ClothingSearchConditionDto> conditions, ClothingProductFamily family, ClothingProductVariant? variant) =>
        conditions.All(condition => condition.Kind == ExtractionConditionKind.Preferred
            || Matches(condition, family, variant) == (condition.Kind == ExtractionConditionKind.Required));

    private static int Preferences(IEnumerable<ClothingSearchConditionDto> conditions, ClothingProductFamily family, ClothingProductVariant? variant) =>
        conditions.Count(condition => condition.Kind == ExtractionConditionKind.Preferred && Matches(condition, family, variant));

    private static bool Matches(ClothingSearchConditionDto condition, ClothingProductFamily family, ClothingProductVariant? variant)
    {
        if (condition.Match == ClothingSearchMatch.Range)
        {
            var value = condition.Field switch
            {
                ClothingSearchField.Rating => family.Rating,
                ClothingSearchField.ReviewCount => family.ReviewCount,
                ClothingSearchField.Price => variant?.Price,
                ClothingSearchField.OriginalPrice => variant?.OriginalPrice,
                ClothingSearchField.StockQuantity => variant?.StockQuantity,
                _ => null
            };
            return value is not null && (condition.Minimum is null || (condition.MinimumExclusive ? value > condition.Minimum : value >= condition.Minimum))
                && (condition.Maximum is null || (condition.MaximumExclusive ? value < condition.Maximum : value <= condition.Maximum));
        }

        if (condition.Match == ClothingSearchMatch.Boolean)
        {
            return condition.Flag == (condition.Field == ClothingSearchField.Availability ? variant?.Availability : variant?.IsOnSale);
        }

        var text = condition.Field switch
        {
            ClothingSearchField.Text => family.ProductName + " " + family.Description,
            ClothingSearchField.ProductName => family.ProductName,
            ClothingSearchField.Description => family.Description,
            ClothingSearchField.Brand => family.Brand,
            ClothingSearchField.Category => family.Category,
            ClothingSearchField.ProductType => family.ProductType,
            ClothingSearchField.Audience => family.Audience,
            ClothingSearchField.Material => family.Material,
            ClothingSearchField.Fit => family.Fit,
            ClothingSearchField.Season => family.Season,
            ClothingSearchField.Style => family.Style,
            ClothingSearchField.Pattern => family.Pattern,
            ClothingSearchField.Color => variant?.Color,
            ClothingSearchField.Size => variant?.Size,
            ClothingSearchField.Currency => variant?.Currency,
            _ => null
        };
        if (text is null || condition.Values is not { } values)
        {
            return false;
        }

        return condition.Match == ClothingSearchMatch.FullText
            ? Words(values.Single()).All(word => Words(text).Contains(word, StringComparer.OrdinalIgnoreCase))
            : values.Contains(text, condition.Field == ClothingSearchField.Brand ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
    }

    private static string[] Words(string value) => value.Split([' ', '.', ',', '–', '&'], StringSplitOptions.RemoveEmptyEntries);
}
