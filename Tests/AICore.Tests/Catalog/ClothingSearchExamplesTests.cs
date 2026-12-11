namespace AICore.Tests.Catalog;

[TestClass]
public sealed class ClothingSearchExamplesTests(TestContext context)
{
    private const string Simple = "Pólót kérek.";
    private const string Complex = "Bordó vagy bézs esőkabátot kérek, maximum 28000 forintért, készletről. Az akció előny, Amber Loom ne legyen.";
    private const string Refine = "Inkább XL-eset, a legdrágább elöl.";
    private const string Rated = "Akciós pamut pólókat kérek, a legjobb értékelés legyen elöl.";
    private const string Browse = "A teljes katalógust kérem, legolcsóbb elöl.";
    private const string LiveOption = "AICORE_ETAP45_LIVE_CATALOG";

    [TestMethod]
    [DataRow(CatalogSeedProfile.Development)]
    [DataRow(CatalogSeedProfile.Benchmark)]
    public async Task VerifiesSyntheticModelExamplesAgainstTheSelectedCatalog(CatalogSeedProfile profile)
    {
        var token = context.CancellationToken;
        var indexName = SeedGenerator.IndexFor(profile) ?? throw new InvalidOperationException("The selected example profile has no index.");
        var seed = AdvancedClothingSeed.Generate(profile, token);
        var shirts = seed.Products.Where(product => product.ProductType == "póló")
            .Select(product => new ExampleMatch(product, AllOffsets(product))).ToArray();
        var jackets = seed.Products.Where(product => product.ProductType == "esőkabát" && product.Brand != "Amber Loom")
            .Select(product => new ExampleMatch(product, JacketOffsets(product, xlOnly: false)))
            .Where(match => match.Offsets.Length > 0)
            .OrderByDescending(match => match.Offsets.Any(offset => match.Family.Variants[offset].IsOnSale))
            .ThenBy(match => match.Family.ProductId, StringComparer.Ordinal).ToArray();
        var refined = jackets.Select(match => new ExampleMatch(match.Family, JacketOffsets(match.Family, xlOnly: true)))
            .Where(match => match.Offsets.Length > 0)
            .OrderByDescending(match => match.Family.Variants[match.Offsets[0]].Price)
            .ThenBy(match => match.Family.ProductId, StringComparer.Ordinal).ToArray();
        var rated = shirts.Select(match => new ExampleMatch(match.Family,
                match.Offsets.Where(offset => match.Family.Variants[offset].IsOnSale).ToArray()))
            .Where(match => match.Offsets.Length > 0).OrderByDescending(match => match.Family.Rating)
            .ThenBy(match => match.Family.ProductId, StringComparer.Ordinal).ToArray();
        var browse = seed.Products.Select(product => new ExampleMatch(product, AllOffsets(product)
                .OrderBy(offset => product.Variants[offset].Price).ThenBy(offset => product.Variants[offset].Sku, StringComparer.Ordinal).ToArray()))
            .OrderBy(match => match.Family.Variants[match.Offsets[0]].Price)
            .ThenBy(match => match.Family.ProductId, StringComparer.Ordinal).ToArray();
        Assert.IsGreaterThan(0, jackets.Length);
        Assert.IsGreaterThan(0, refined.Length);
        Assert.IsGreaterThan(0, rated.Length);

        var useLive = string.Equals(Environment.GetEnvironmentVariable(LiveOption), "true", StringComparison.OrdinalIgnoreCase);
        using var syntheticIndex = new SyntheticClothingIndex(indexName);
        var samples = new Queue<ExampleMatch[]>(new[] { shirts, jackets, refined, rated, browse, browse });
        syntheticIndex.AdvancedSearchReply = request =>
        {
            var sample = samples.Dequeue();
            var offset = request.GetProperty("from").GetInt32();
            var matches = sample.Skip(offset).Take(ClothingSearchCriteria.PageSize)
                .Select(match => new AdvancedClothingQueryTests.MatchingFamily(match.Family, match.Offsets)).ToArray();
            return AdvancedClothingQueryTests.PageResponse(sample.Length, matches, indexName);
        };

        var packaged = useLive ? AppSettings.Load() : null;
        using var packagedLifetime = packaged as IDisposable;
        using var configuration = new ConfigurationManager();
        using var live = packaged is null ? null : RegisterReadOnlyCatalog(packaged, configuration, profile);
        var search = live?.GetRequiredService<IClothingProductSearch>() ?? AdvancedClothingQueryTests.OpenSearch(syntheticIndex, indexName);
        var provider = new SyntheticChat.Provider((request, _) => Task.FromResult(StatefulClothingSearchTests.Reply(request.UserPrompt switch
        {
            Simple => """
                {"intent":"productSearch","edits":[
                {"operation":"set","evidence":"Pólót","condition":{"field":"productType","kind":"required","match":"exactMatch","values":["póló"]}}]}
                """,
            Complex => """
                {"intent":"productSearch","reset":true,"resetEvidence":"Bordó vagy bézs esőkabátot kérek","edits":[
                {"operation":"set","evidence":"esőkabátot","condition":{"field":"productType","kind":"required","match":"exactMatch","values":["esőkabát"]}},
                {"operation":"set","evidence":"Bordó vagy bézs","condition":{"field":"color","kind":"required","match":"anyOf","values":["bordó","bézs"]}},
                {"operation":"set","evidence":"maximum 28000 forintért","condition":{"field":"price","kind":"required","match":"range","maximum":28000}},
                {"operation":"set","evidence":"forintért","condition":{"field":"currency","kind":"required","match":"exactMatch","values":["HUF"]}},
                {"operation":"set","evidence":"készletről","condition":{"field":"availability","kind":"required","match":"boolean","flag":true}},
                {"operation":"set","evidence":"akció előny","condition":{"field":"isOnSale","kind":"preferred","match":"boolean","flag":true}},
                {"operation":"set","evidence":"Amber Loom ne legyen","condition":{"field":"brand","kind":"excluded","match":"exactMatch","values":["Amber Loom"]}}]}
                """,
            Refine => """
                {"intent":"productSearch","sort":"mostExpensive","sortEvidence":"legdrágább elöl","edits":[
                {"operation":"set","evidence":"XL-eset","condition":{"field":"size","kind":"required","match":"exactMatch","values":["XL"]}}]}
                """,
            Rated => """
                {"intent":"productSearch","reset":true,"resetEvidence":"Akciós pamut pólókat kérek","sort":"bestRated",
                "sortEvidence":"legjobb értékelés legyen elöl","edits":[
                {"operation":"set","evidence":"pólókat","condition":{"field":"productType","kind":"required","match":"exactMatch","values":["póló"]}},
                {"operation":"set","evidence":"pamut pólókat","condition":{"field":"text","kind":"required","match":"fullText","values":["pamut póló"]}},
                {"operation":"set","evidence":"Akciós","condition":{"field":"isOnSale","kind":"required","match":"boolean","flag":true}}]}
                """,
            Browse => """
                {"intent":"productSearch","allProducts":true,"resetEvidence":"A teljes katalógust kérem","sort":"cheapest","sortEvidence":"legolcsóbb elöl","edits":[]}
                """,
            _ => throw new AssertFailedException("Paging must not reach the synthetic model.")
        })));
        await using var host = new ConsoleSessionFixture();
        await host.StartAsync(token, createModule: services => StatefulClothingSearchTests.CreateModule(
            services.GetRequiredService<SessionService>(), search, provider, services.GetRequiredService<LlmCallExecutor>()),
            model: SyntheticChat.Model(contextWindow: 8_192));
        using var terminal = new ConsoleTestTerminal();
        using var settings = host.CreateSettings("en");
        await using var console = ConsoleRegistration.BuildServiceProvider(settings, terminal);
        var session = console.GetRequiredService<ChatSession>();
        var chat = console.GetRequiredService<ChatHubClient>();
        await session.CreateAsync(token);

        await VerifyStepAsync(Simple, shirts, 0);
        await VerifyStepAsync(Complex, jackets, 0);
        await VerifyStepAsync(Refine, refined, 0);
        await VerifyStepAsync(Rated, rated, 0);
        await VerifyStepAsync(Browse, browse, 0);
        await VerifyStepAsync("/next", browse, ClothingSearchCriteria.PageSize);
        Assert.HasCount(5, provider.Requests);
        Assert.AreEqual(5L, session.SessionUsage?.ReportedCallCount);
        Assert.AreEqual(300L, session.SessionUsage?.ReportedTokens?.Total);
        Assert.AreEqual(0L, session.SessionUsage?.ReservedCallCount);

        async Task VerifyStepAsync(string prompt, ExampleMatch[] expected, int offset)
        {
            var response = await chat.ChatAsync(session.PrepareRequest(prompt, ClothingSearchModule.ModuleId), token);
            Assert.IsNull(response.ErrorCode);
            Assert.IsNotNull(response.ClothingSearch, response.Text);
            Assert.AreEqual(ChatRecovery.Restored, await session.RecoverAsync(token));
            Assert.AreEqual(response.Turn?.RequestId, session.LatestTurn?.Receipt.RequestId);
            Assert.AreEqual(response.Text, session.Entries[^1].Content);
            Assert.AreEqual(offset, session.LatestTurn?.Response?.ClothingSearch?.Offset);
            var page = response.ClothingSearch;
            Assert.AreEqual(expected.Length, page.Total, prompt);
            Assert.AreEqual(offset, page.Offset, prompt);
            var expectedPage = expected.Skip(offset).Take(ClothingSearchCriteria.PageSize).ToArray();
            CollectionAssert.AreEqual(expectedPage.Select(match => match.Family.ProductId).ToArray(),
                page.Products.Select(match => match.ProductId).ToArray(), prompt);
            foreach (var (expectedHit, actual) in expectedPage.Zip(page.Products))
            {
                CollectionAssert.AreEqual(expectedHit.Offsets.Select(index => expectedHit.Family.Variants[index].Sku).ToArray(),
                    actual.Variants.Select(variant => variant.Sku).ToArray(), prompt);
            }

            if (page.Products.FirstOrDefault() is { } first)
            {
                var match = first.Variants[0];
                StringAssert.Contains(response.Text, first.ProductName);
                StringAssert.Contains(response.Text, match.Currency);
                if (match.IsOnSale)
                {
                    StringAssert.Contains(response.Text, "original price");
                }

                context.WriteLine(FormattableString.Invariant(
                    $"{profile} {prompt} | total={page.Total} offset={page.Offset} first={first.ProductId} {first.ProductName} / {match.Sku} {match.Color} {match.Size} {match.Price} {match.Currency} stock={match.StockQuantity}"));
            }
        }
    }

    private static ServiceProvider RegisterReadOnlyCatalog(IConfiguration packaged, ConfigurationManager configuration, CatalogSeedProfile profile)
    {
        configuration.AddConfiguration(packaged);
        configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Elasticsearch:CatalogSearchProfile"] = profile.ToString(),
            ["Elasticsearch:CatalogSeedProfile"] = nameof(CatalogSeedProfile.Disabled)
        });
        var local = configuration.GetRequiredSection(LocalDataOptions.SectionName).Get<LocalDataOptions>()
            ?? throw new InvalidOperationException("Missing local data settings for the read-only example.");
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton(new LocalDataPaths(local));
        ElasticsearchRegistration.Register(services, configuration);
        return services.BuildServiceProvider();
    }

    private static int[] AllOffsets(ClothingProductFamily family) => Enumerable.Range(0, family.Variants.Length).ToArray();

    private static int[] JacketOffsets(ClothingProductFamily family, bool xlOnly)
    {
        var offsets = Enumerable.Range(0, family.Variants.Length).Where(index =>
        {
            var variant = family.Variants[index];
            return variant.Color is "bordó" or "bézs" && variant.Price <= 28_000m && variant.Availability && (!xlOnly || variant.Size == "XL");
        });
        return xlOnly ? offsets.OrderByDescending(index => family.Variants[index].Price)
            .ThenBy(index => family.Variants[index].Sku, StringComparer.Ordinal).ToArray()
            : offsets.OrderByDescending(index => family.Variants[index].IsOnSale)
                .ThenBy(index => family.Variants[index].Sku, StringComparer.Ordinal).ToArray();
    }

    private sealed record ExampleMatch(ClothingProductFamily Family, int[] Offsets);
}
