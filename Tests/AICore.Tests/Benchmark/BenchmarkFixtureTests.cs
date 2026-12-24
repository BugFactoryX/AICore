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
    public async Task LoadsAllStructuredExtractionCasesWithoutDialogueMetadata()
    {
        var extraction = await new BenchmarkScenarioLoader().LoadAsync("clothing-extraction", context.CancellationToken);
        Assert.HasCount(6, extraction.Cases);
        Assert.IsNull(extraction.Catalog);
        Assert.IsTrue(extraction.Cases.All(item => item.ExpectedExtraction is not null && item.Turns is null && item.ExpectedIds is null));
    }

    [TestMethod]
    public void LegacyIdScoringPreservesOrderingAndDistinguishesUnsupportedConditionsFromInvalidResponses()
    {
        var evaluator = new ClothingSearchEvaluator();
        var testCase = new BenchmarkCase("ordered", "XL", ExpectedIds: ["DEMO-01", "DEMO-05"]);
        Assert.AreEqual("/extract XL", evaluator.CreateRequest(testCase).Prompt);
        var answer = new ExtractionResponseDto(ExtractionResponseDto.CurrentVersion, [], ["demo-01", "demo-05"], []);
        Assert.AreEqual(BenchmarkScore.Correct, evaluator.Evaluate(testCase, JsonSerializer.Serialize(answer, JsonSerializerOptions.Web)));
        var reversed = answer with { MatchedIds = ["DEMO-05", "DEMO-01"] };
        Assert.AreEqual(BenchmarkScore.Incorrect, evaluator.Evaluate(testCase, JsonSerializer.Serialize(reversed, JsonSerializerOptions.Web)));
        Assert.AreEqual(BenchmarkScore.Unscored, evaluator.Evaluate(testCase, "invalid response"));
        var unsupported = answer with
        {
            MatchedIds = [],
            Issues = [new(ExtractionIssueCode.UnsupportedCondition, ClothingFields.Color, ExtractionConditionKind.Required)]
        };
        var empty = testCase with { ExpectedIds = [] };
        Assert.AreEqual(BenchmarkScore.Correct, evaluator.Evaluate(empty, JsonSerializer.Serialize(unsupported, JsonSerializerOptions.Web)));
    }

    [TestMethod]
    public async Task RechecksJournalWhenOwnerExitsWithoutPublishing()
    {
        var token = context.CancellationToken;
        using var data = new PrivateSessionTestData();
        using var settings = new ConfigurationManager();
        settings.AddInMemoryCollection(new Dictionary<string, string?>
        {
            [$"{LocalDataOptions.SectionName}:{nameof(LocalDataOptions.RootPath)}"] = data.Paths.RootPath
        });
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddBenchmark(settings);
        var id = Guid.NewGuid();
        var paths = new Lazy<LocalDataPaths>(() => data.Paths);
        var writer = new BenchmarkResultStore(paths);
        var run = new BenchmarkRunSnapshot(new(id, "clothing-extraction", "exact-shirt"), "test", DateTimeOffset.UtcNow, 2,
            BenchmarkRunState.Running);
        var attempt = new BenchmarkCaseCheckpoint(0, "exact-shirt", 1, Warmup: false);
        using var slot = writer.AcquireSlot();
        using var lease = writer.AcquireRun(id);
        await writer.SaveRunAsync(run, token);
        await writer.AppendAsync(id, attempt, token);
        services.AddSingleton(new BenchmarkResultStore(paths, afterJournalRead: async cancellationToken =>
        {
            if (lease.CanRead)
            {
                await writer.AppendAsync(id, attempt with { Outcome = BenchmarkOutcome.Cancelled }, cancellationToken);
                lease.Dispose();
                slot.Dispose();
            }
        }));
        await using var provider = services.BuildServiceProvider();
        var runner = provider.GetRequiredService<BenchmarkRunService>();
        var status = await runner.GetStatusAsync(id, token);
        Assert.AreEqual(BenchmarkRunState.Interrupted, status.State);
        Assert.AreEqual(0, status.Counts.Uncertain);
        Assert.AreEqual(1, status.Counts.Cancelled);
    }

    [TestMethod]
    public async Task DetectsJournalGrowthBetweenEqualCancelledSnapshots()
    {
        var token = context.CancellationToken;
        using var data = new PrivateSessionTestData();
        using var settings = new ConfigurationManager();
        settings.AddInMemoryCollection(new Dictionary<string, string?>
        {
            [$"{LocalDataOptions.SectionName}:{nameof(LocalDataOptions.RootPath)}"] = data.Paths.RootPath
        });
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddBenchmark(settings);
        var id = Guid.NewGuid();
        var paths = new Lazy<LocalDataPaths>(() => data.Paths);
        var writer = new BenchmarkResultStore(paths);
        var run = new BenchmarkRunSnapshot(new(id, "clothing-extraction", "exact-shirt"), "test", DateTimeOffset.UtcNow, 2,
            BenchmarkRunState.Cancelled, MeasuredSeconds: null);
        var first = new BenchmarkCaseCheckpoint(0, "exact-shirt", 1, Warmup: false);
        var second = new BenchmarkCaseCheckpoint(1, "exact-shirt", 2, Warmup: false);
        using var slot = writer.AcquireSlot();
        using var lease = writer.AcquireRun(id);
        await writer.AppendAsync(id, first, token);
        await writer.AppendAsync(id, first with { Outcome = BenchmarkOutcome.Cancelled }, token);
        await writer.SaveRunAsync(run, token);
        var resumed = false;
        var finished = false;
        services.AddSingleton(new BenchmarkResultStore(paths,
            beforeJournalRead: async cancellationToken =>
            {
                if (!resumed)
                {
                    resumed = true;
                    await writer.SaveRunAsync(run with { State = BenchmarkRunState.Running }, cancellationToken);
                    await writer.AppendAsync(id, second, cancellationToken);
                }
            },
            afterJournalRead: async cancellationToken =>
            {
                if (!finished)
                {
                    finished = true;
                    await writer.AppendAsync(id, second with { Outcome = BenchmarkOutcome.Cancelled }, cancellationToken);
                    await writer.SaveRunAsync(run, cancellationToken);
                }
            }));
        await using var provider = services.BuildServiceProvider();
        var runner = provider.GetRequiredService<BenchmarkRunService>();
        var status = await runner.GetStatusAsync(id, token);
        Assert.AreEqual(BenchmarkRunState.Cancelled, status.State);
        Assert.AreEqual(0, status.Counts.Uncertain);
        Assert.AreEqual(2, status.Counts.Cancelled);
    }

    [TestMethod]
    public async Task BoundsObservationWhenSnapshotKeepsChanging()
    {
        const int maxReads = 4;
        var token = context.CancellationToken;
        using var data = new PrivateSessionTestData();
        using var settings = new ConfigurationManager();
        settings.AddInMemoryCollection(new Dictionary<string, string?>
        {
            [$"{LocalDataOptions.SectionName}:{nameof(LocalDataOptions.RootPath)}"] = data.Paths.RootPath
        });
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddBenchmark(settings);
        var id = Guid.NewGuid();
        var paths = new Lazy<LocalDataPaths>(() => data.Paths);
        var writer = new BenchmarkResultStore(paths);
        var run = new BenchmarkRunSnapshot(new(id, "clothing-extraction", "exact-shirt"), "test", DateTimeOffset.UtcNow, 2,
            BenchmarkRunState.Starting);
        using var slot = writer.AcquireSlot();
        using var lease = writer.AcquireRun(id);
        await writer.SaveRunAsync(run, token);
        var reads = 0;
        services.AddSingleton(new BenchmarkResultStore(paths, async cancellationToken =>
        {
            reads++;
            Assert.IsTrue(reads <= maxReads);
            run = run with { State = run.State == BenchmarkRunState.Starting ? BenchmarkRunState.Running : BenchmarkRunState.Starting };
            await writer.SaveRunAsync(run, cancellationToken);
        }));
        await using var provider = services.BuildServiceProvider();
        var runner = provider.GetRequiredService<BenchmarkRunService>();
        var error = await Assert.ThrowsExactlyAsync<BenchmarkRunException>(() => runner.GetStatusAsync(id, token));
        Assert.AreEqual(BenchmarkError.Busy, error.Error);
        Assert.AreEqual(maxReads, reads);
    }

    [TestMethod]
    public async Task ReadsAndComparesHistoricalJournalWithoutItsOriginalProfile()
    {
        const string profileId = "historical-search";
        const string fingerprint = "971E1872706ED90C5D0BC09136C4985B9730770A3B4D0AC58BAC8E1030AA31D5:479B891A810AF1E19447F39B41826E4FB6C50091F1090A907655D5A06D42D96E";
        var token = context.CancellationToken;
        using var data = new PrivateSessionTestData();
        using var settings = new ConfigurationManager();
        settings.AddInMemoryCollection(new Dictionary<string, string?>
        {
            [$"{LocalDataOptions.SectionName}:{nameof(LocalDataOptions.RootPath)}"] = data.Paths.RootPath
        });
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddBenchmark(settings);
        await using var provider = services.BuildServiceProvider();
        var runner = provider.GetRequiredService<BenchmarkRunService>();
        var store = provider.GetRequiredService<BenchmarkResultStore>();
        var id = Guid.NewGuid();
        var runtime = new ChatRuntimeRevisionDto(ClothingSearchModule.ModuleId, "test", "Synthetic", "example", false, null, null, 30)
        {
            Catalog = new ClothingCatalogRevisionDto("recorded-index", 4),
            PromptSha256 = new string('A', 64)
        };
        var target = new ActiveModuleDto(runtime.ModuleId, runtime.Provider, runtime.ModelId) { RuntimeRevision = runtime };
        var run = new BenchmarkRunSnapshot(new(id, profileId, "black-nike-xl", 1), fingerprint, DateTimeOffset.UtcNow, 1,
            BenchmarkRunState.Completed, target, EvaluatorRevision: "clothing-search/3");
        using (store.AcquireSlot())
        using (store.AcquireRun(id))
        {
            await store.SaveRunAsync(run, token);
        }

        var path = Path.Combine(data.Paths.BenchmarkDirectory, id.ToString("N"), "cases.jsonl");
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Options = FileOptions.Asynchronous };
        if (!OperatingSystem.IsWindows())
        {
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        }

        await using (var file = new FileStream(path, options))
        await using (var writer = new StreamWriter(file))
        {
            await writer.WriteAsync(("""
            {"sequence":0,"caseId":"black-nike-xl","repetition":1,"warmup":false,"outcome":"started","score":"unscored"}
            {"sequence":0,"caseId":"black-nike-xl","repetition":1,"warmup":false,"outcome":"succeeded","durationMs":10,"score":"correct"}
            """ + "\n").AsMemory(), token);
        }

        var report = await runner.GetResultsAsync(id, token);
        Assert.AreEqual(fingerprint, report.Status.ScenarioFingerprint);
        Assert.AreEqual(1, report.Status.Counts.Correct);
        Assert.AreEqual(1d, report.Metrics.AnswerAccuracy);
        Assert.AreEqual("comparable", (await runner.CompareBenchmarksAsync(id, id, token)).Comparability);
        Assert.IsNull(report.Dialogue);
        Assert.IsNull(report.Status.Plan);

        using (store.AcquireSlot())
        using (store.AcquireRun(id))
        {
            await store.SaveRunAsync(run with { State = BenchmarkRunState.Interrupted }, token);
        }

        var original = await File.ReadAllBytesAsync(path, token);
        var error = await Assert.ThrowsExactlyAsync<BenchmarkRunException>(() => runner.ResumeBenchmarkAsync(id, token));
        Assert.AreEqual(BenchmarkError.InvalidProfile, error.Error);
        CollectionAssert.AreEqual(original, await File.ReadAllBytesAsync(path, token));
        Assert.AreEqual(BenchmarkRunState.Interrupted, (await runner.GetStatusAsync(id, token)).State);
    }

    [TestMethod]
    public async Task StoreCreatesPrivateFilesForLeasesJournalAndPublication()
    {
        var token = context.CancellationToken;
        using var data = new PrivateSessionTestData();
        var store = new BenchmarkResultStore(new Lazy<LocalDataPaths>(() => data.Paths));
        var scenario = await new BenchmarkScenarioLoader().LoadAsync("clothing-extraction", token);
        var id = Guid.NewGuid();
        var testCase = scenario.Cases.Single(item => item.Id == "exact-shirt");
        var expected = testCase.ExpectedExtraction;
        Assert.IsNotNull(expected);
        var answer = new ExtractionResponseDto(ExtractionResponseDto.CurrentVersion, expected.Conditions, expected.MatchedIds, []);
        var evaluation = StructuredExtractionEvaluator.Evaluate(expected, JsonSerializer.Serialize(answer, JsonSerializerOptions.Web));
        var run = new BenchmarkRunSnapshot(new(id, scenario.Profile.Id, testCase.Id), scenario.Fingerprint, DateTimeOffset.UtcNow, 1,
            BenchmarkRunState.Starting, EvaluatorRevision: StructuredExtractionEvaluator.Revision);
        using (store.AcquireSlot())
        using (store.AcquireRun(id))
        {
            await store.SaveRunAsync(run, token);
            var checkpoint = new BenchmarkCaseCheckpoint(0, testCase.Id, 1, Warmup: false);
            await store.AppendAsync(id, checkpoint, token);
            await store.AppendAsync(id, checkpoint with
            {
                Outcome = BenchmarkOutcome.Succeeded,
                Score = BenchmarkScore.Correct,
                Extraction = evaluation,
                DurationMs = 10
            }, token);
            await store.PublishRunAsync(run with { State = BenchmarkRunState.Completed }, token);
        }

        var files = Directory.GetFiles(data.Paths.BenchmarkDirectory, "*", SearchOption.AllDirectories);
        Assert.HasCount(7, files);
        foreach (var file in files)
        {
            LocalDataAccess.ValidateFile(file);
            if (!OperatingSystem.IsWindows())
            {
                Assert.AreEqual(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(file), file);
            }
        }

        Assert.AreEqual(BenchmarkRunState.Completed, (await store.ReadRunAsync(id, token))?.State);
        Assert.AreEqual(BenchmarkScore.Correct, (await store.ReadCasesAsync(id, token)).Values.Single().Score);
    }

    [TestMethod]
    public void WrongIntentCountsAllApplicableMissingFields()
    {
        var criteria = new ClothingSearchCriteriaDto(
        [
            new(ClothingSearchField.Price, ExtractionConditionKind.Required, ClothingSearchMatch.Range, Maximum: 5000),
            new(ClothingSearchField.Color, ExtractionConditionKind.Preferred, ClothingSearchMatch.ExactMatch, ["fekete"]),
            new(ClothingSearchField.Brand, ExtractionConditionKind.Excluded, ClothingSearchMatch.ExactMatch, ["maple verge"])
        ], ClothingSearchSort.Relevance);
        var expected = new BenchmarkSearchExpectationDto(BenchmarkSearchIntent.Search, criteria, [], Total: 0);
        var response = new ChatResponseDto("Clarification") { ClothingSearchOutcome = ClothingSearchOutcome.Clarification };
        var evaluation = AdvancedClothingEvaluator.Evaluate(expected, null, response, null, null);

        Assert.IsNotNull(evaluation);
        Assert.IsFalse(evaluation.Intent);
        Assert.AreEqual(false, evaluation.Required);
        Assert.AreEqual(false, evaluation.Preferred);
        Assert.AreEqual(false, evaluation.Excluded);
        Assert.AreEqual(false, evaluation.NumericRange);
        Assert.IsNotNull(evaluation.Differences);
        Assert.HasCount(3, evaluation.Differences);
        var withoutFilters = expected with { Criteria = criteria with { Conditions = [] } };
        var browsing = AdvancedClothingEvaluator.Evaluate(withoutFilters, null, response, null, null);
        Assert.IsNotNull(browsing);
        Assert.IsNull(browsing.Required);
        Assert.IsNull(browsing.NumericRange);
        Assert.IsNull(AdvancedClothingEvaluator.Evaluate(expected, null, new ChatResponseDto("Unknown"), null, null));
    }

    [TestMethod]
    [DataRow(false, false)]
    [DataRow(false, true)]
    [DataRow(true, false)]
    public async Task PreviousEvaluatorCanOnlyRecoverFullyRecordedReports(bool complete, bool lastAttemptStarted)
    {
        const string profileId = "clothing-search-v2";
        const string caseId = "basic-shirt";
        var token = context.CancellationToken;
        using var data = new PrivateSessionTestData();
        using var settings = new ConfigurationManager();
        settings.AddInMemoryCollection(new Dictionary<string, string?>
        {
            [$"{LocalDataOptions.SectionName}:{nameof(LocalDataOptions.RootPath)}"] = data.Paths.RootPath
        });
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddBenchmark(settings);
        await using var provider = services.BuildServiceProvider();
        var runner = provider.GetRequiredService<BenchmarkRunService>();
        var store = provider.GetRequiredService<BenchmarkResultStore>();
        var scenario = await new BenchmarkScenarioLoader().LoadAsync(profileId, token);
        var plan = await runner.GetProfilePlanAsync(profileId, token);
        Assert.IsNotNull(plan);
        var previous = plan with
        {
            MeasuredTurns = 2,
            MeasuredModelCalls = 2,
            EvaluatorRevision = AdvancedClothingEvaluator.PreviousRevision
        };
        var id = Guid.NewGuid();
        var run = new BenchmarkRunSnapshot(new(id, profileId, caseId), scenario.Fingerprint, DateTimeOffset.UtcNow, 2,
            BenchmarkRunState.Interrupted, EvaluatorRevision: previous.EvaluatorRevision, Plan: previous);
        using (store.AcquireSlot())
        using (store.AcquireRun(id))
        {
            await store.SaveRunAsync(run, token);
            const int workItems = 3;
            for (var sequence = 0; sequence < workItems; sequence++)
            {
                var checkpoint = new BenchmarkCaseCheckpoint(sequence, caseId, Math.Max(1, sequence), sequence == 0);
                if (sequence == workItems - 1 && !complete && !lastAttemptStarted)
                {
                    break;
                }

                await store.AppendAsync(id, checkpoint, token);
                if (sequence == workItems - 1 && lastAttemptStarted)
                {
                    break;
                }

                await store.AppendAsync(id, checkpoint with
                {
                    Outcome = BenchmarkOutcome.Succeeded,
                    Score = sequence == 0 ? BenchmarkScore.Unscored : BenchmarkScore.Correct,
                    DurationMs = 10
                }, token);
            }
        }

        if (!complete)
        {
            var journal = Path.Combine(data.Paths.BenchmarkDirectory, id.ToString("N"), "cases.jsonl");
            await File.AppendAllTextAsync(journal, "partial", token);
            var original = await File.ReadAllBytesAsync(journal, token);
            var error = await Assert.ThrowsExactlyAsync<BenchmarkRunException>(() => runner.ResumeBenchmarkAsync(id, token));
            Assert.AreEqual(BenchmarkError.IncompatibleRun, error.Error);
            CollectionAssert.AreEqual(original, await File.ReadAllBytesAsync(journal, token));
            return;
        }

        var recovered = await runner.ResumeBenchmarkAsync(id, token);
        Assert.AreEqual(previous, recovered.Plan);
        var result = await runner.WaitForResultAsync(id, token);
        Assert.AreEqual(BenchmarkRunState.Completed, result.Status.State);
        Assert.AreEqual(2, result.Status.Counts.Correct);
        Assert.AreEqual(previous, result.Status.Plan);
        var saved = await store.ReadRunAsync(id, token);
        Assert.IsNotNull(saved);
        var samples = (await store.ReadCasesAsync(id, token)).Values;
        var candidate = saved with
        {
            EvaluatorRevision = AdvancedClothingEvaluator.Revision,
            Plan = previous with
            { EvaluatorRevision = AdvancedClothingEvaluator.Revision }
        };
        var comparison = BenchmarkReport.Compare(saved, samples, candidate, samples);
        Assert.AreEqual("incompatible", comparison.Comparability);
        CollectionAssert.Contains(comparison.Conditions, "evaluatorMismatch");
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
