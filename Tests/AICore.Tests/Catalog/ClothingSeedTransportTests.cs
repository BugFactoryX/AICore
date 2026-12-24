namespace AICore.Tests.Catalog;

[TestClass]
public sealed class ClothingSeedTransportTests(TestContext context)
{
    [TestMethod]
    public async Task ManagedLocalSeedCreatesAndRecognizesItsLegacyIndex()
    {
        using var data = new PrivateSessionTestData();
        using var index = new SyntheticClothingIndex(SeedGenerator.ClothingIndexName) { AllowLocalSeed = true };
        var seed = CreateLocalGenerator(data, index);
        await seed.SeedAsync(context.CancellationToken);

        Assert.AreEqual(5, index.Documents.Count);
        Assert.IsTrue(index.Documents.ContainsKey("DEMO-01"));
        Assert.AreEqual("legacy-v1", index.Mapping?.GetProperty("_meta").GetProperty("aicore_local_seed").GetString());
        Assert.AreEqual(1, index.Requests.Count(request => request.Method == HttpMethod.Put));

        index.Requests.Clear();
        await seed.SeedAsync(context.CancellationToken);
        Assert.AreEqual(5, index.Documents.Count);
        Assert.IsFalse(index.Requests.Any(request => request.Method == HttpMethod.Put || request.Method == HttpMethod.Post));
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task LegacySeedVerifiesAConcurrentDocumentWithoutOverwritingIt(bool different)
    {
        using var data = new PrivateSessionTestData();
        var expected = new ClothingProduct("DEMO-01", "Nike", "póló", "férfi", "fekete", "XL");
        var concurrent = different ? expected with { Brand = "Other brand" } : expected;
        using var index = new SyntheticClothingIndex(SeedGenerator.ClothingIndexName)
        {
            AllowLocalSeed = true,
            ConcurrentLegacyProduct = concurrent
        };
        var seed = CreateLocalGenerator(data, index);
        if (different)
        {
            await Assert.ThrowsExactlyAsync<InvalidDataException>(() => seed.SeedAsync(context.CancellationToken));
        }
        else
        {
            await seed.SeedAsync(context.CancellationToken);
        }

        Assert.HasCount(5, index.Documents);
        Assert.AreEqual(concurrent, index.Documents[concurrent.ProductId].Deserialize<ClothingProduct>(JsonSerializerOptions.Web));
        Assert.HasCount(1, index.Requests.Where(request => request.Path.EndsWith("/_bulk", StringComparison.Ordinal)));
    }

    [TestMethod]
    [DataRow(0)]
    [DataRow(1)]
    public async Task LegacySearchRejectsAnIncompleteShardResponse(int failedShards)
    {
        using var index = new SyntheticClothingIndex(SeedGenerator.ClothingIndexName)
        {
            SearchReply = _ => new
            {
                took = 1,
                timed_out = false,
                _shards = new { total = 2, successful = 1, failed = failedShards },
                hits = new { hits = Array.Empty<object>() }
            }
        };
        var search = new ClothingProductSearch(index.CreateClient(), SeedGenerator.ClothingIndexName, SyntheticClothingIndex.ClusterName,
            SyntheticClothingIndex.ClusterUuid, true, NullLogger<ClothingProductSearch>.Instance);

        await Assert.ThrowsAsync<HttpRequestException>(() => search.FindAsync([], context.CancellationToken));

        index.SearchReply = null;
        Assert.IsEmpty(await search.FindAsync([], context.CancellationToken));
    }

    [TestMethod]
    public async Task UnacknowledgedLocalCreationReadsTheOwnedIndexWithoutIssuingAnotherCreate()
    {
        using var data = new PrivateSessionTestData();
        using var index = new SyntheticClothingIndex(SeedGenerator.ClothingIndexName) { AllowLocalSeed = true, AcknowledgeIndex = false };

        await CreateLocalGenerator(data, index).SeedAsync(context.CancellationToken);

        Assert.HasCount(5, index.Documents);
        Assert.HasCount(1, index.Requests.Where(request => request.Method == HttpMethod.Put));
        Assert.IsTrue(index.Requests.Any(request => request == (HttpMethod.Get, $"/{SeedGenerator.ClothingIndexName}")));
    }

    [TestMethod]
    [DataRow(false, 1, true)]
    [DataRow(true, 2, true)]
    [DataRow(true, 1, false)]
    public async Task LocalSeedLeavesUnmarkedSharedAndForeignCatalogsReadOnly(bool allowSeed, int nodes, bool markedIndex)
    {
        using var data = new PrivateSessionTestData();
        using var index = new SyntheticClothingIndex(SeedGenerator.ClothingIndexName) { AllowLocalSeed = allowSeed, LocalNodeCount = nodes };
        var client = index.CreateClient();
        using var mapping = JsonDocument.Parse(client.RequestResponseSerializer.SerializeToString(ClothingIndexMapping.Legacy(markedIndex)));
        index.Mapping = mapping.RootElement.Clone();

        await CreateLocalGenerator(data, index).SeedAsync(context.CancellationToken);

        Assert.AreEqual(0, index.Documents.Count);
        Assert.IsFalse(index.Requests.Any(request => request.Method == HttpMethod.Put || request.Method == HttpMethod.Post));
    }

    [TestMethod]
    [DataRow(2, 0)]
    [DataRow(3, 1)]
    public async Task LocalSeedRechecksOwnershipBeforeWriting(int denyFromProbe, int indexCreates)
    {
        using var data = new PrivateSessionTestData();
        using var index = new SyntheticClothingIndex(SeedGenerator.ClothingIndexName)
        {
            AllowLocalSeed = true,
            DenyLocalSeedFromProbe = denyFromProbe
        };
        var seed = CreateLocalGenerator(data, index);

        await Assert.ThrowsExactlyAsync<InvalidDataException>(() => seed.SeedAsync(context.CancellationToken));

        Assert.AreEqual(indexCreates, index.Requests.Count(request => request.Method == HttpMethod.Put));
        Assert.IsFalse(index.Requests.Any(request => request.Method == HttpMethod.Post));
    }

    private static SeedGenerator CreateLocalGenerator(PrivateSessionTestData data, SyntheticClothingIndex index) =>
        new(index.CreateClient(), SeedGenerator.ClothingIndexName, null, null, enabled: true,
            Path.Combine(data.Paths.RootPath, "elasticsearch-seed.lock"), NullLogger<SeedGenerator>.Instance, CatalogSeedProfile.Legacy);

    [TestMethod]
    [DataRow(CatalogSeedProfile.Development, SeedGenerator.DevelopmentIndexName, 1_000)]
    [DataRow(CatalogSeedProfile.Benchmark, SeedGenerator.BenchmarkIndexName, 100)]
    public async Task HostedStartupCreatesOnlyTheSelectedCatalogAndLeavesItUnchangedOnRestart(CatalogSeedProfile profile,
        string indexName, int productCount)
    {
        var token = context.CancellationToken;
        using var data = new PrivateSessionTestData();
        using var index = new SyntheticClothingIndex(indexName);
        var client = index.CreateClient();
        using (var host = CreateHost(data, client, profile))
        {
            await host.StartAsync(token);
            await host.StopAsync(token);
        }

        Assert.HasCount(productCount, index.Documents);
        Assert.HasCount(1, index.Requests.Where(request => request == (HttpMethod.Put, $"/{indexName}")));
        Assert.HasCount(1, index.Requests.Where(request => request.Path == $"/{indexName}/_bulk"));
        Assert.IsTrue(index.Requests.All(request => request.Path is "/" or "/_security/user/_has_privileges"
            || request.Path == $"/{indexName}" || request.Path.StartsWith($"/{indexName}/", StringComparison.Ordinal)));
        var saved = index.Documents.ToDictionary(pair => pair.Key, pair => pair.Value.GetRawText(), StringComparer.Ordinal);
        index.Requests.Clear();

        using var restarted = CreateHost(data, client, profile);
        await restarted.StartAsync(token);
        await restarted.StopAsync(token);
        Assert.IsEmpty(index.Requests.Where(IsWrite));
        Assert.HasCount(productCount, index.Documents);
        Assert.IsTrue(index.Documents.All(pair => pair.Value.GetRawText() == saved[pair.Key]));
    }

    [TestMethod]
    public async Task APartialBulkFailureLeavesTheDocumentsForReview()
    {
        var token = context.CancellationToken;
        using var data = new PrivateSessionTestData();
        using var index = new SyntheticClothingIndex(SeedGenerator.BenchmarkIndexName) { FailAfterCreates = 3 };
        var generator = CreateGenerator(data, index.CreateClient(), CatalogSeedProfile.Benchmark);
        await Assert.ThrowsAsync<HttpRequestException>(() => generator.SeedAsync(token));
        Assert.HasCount(3, index.Documents);
        index.Requests.Clear();
        index.FailAfterCreates = null;
        await Assert.ThrowsAsync<InvalidDataException>(() => generator.SeedAsync(token));
        Assert.HasCount(3, index.Documents);
        Assert.IsEmpty(index.Requests.Where(IsWrite));
    }

    [TestMethod]
    [DataRow("cluster")]
    [DataRow("privileges")]
    public async Task RejectsWrongClusterOrInsufficientRightsBeforeCreatingAnIndex(string cause)
    {
        var token = context.CancellationToken;
        using var data = new PrivateSessionTestData();
        using var index = new SyntheticClothingIndex(SeedGenerator.BenchmarkIndexName);
        if (cause == "cluster")
        {
            index.ReturnedClusterUuid = "another-instance";
        }
        else
        {
            index.GrantSeedRights = false;
        }

        var generator = CreateGenerator(data, index.CreateClient(), CatalogSeedProfile.Benchmark);
        var exception = await Assert.ThrowsAsync<HttpRequestException>(() => generator.SeedAsync(token));
        if (cause == "privileges")
        {
            Assert.AreEqual(HttpStatusCode.Forbidden, exception.StatusCode);
        }

        Assert.IsEmpty(index.Requests.Where(IsWrite));
        Assert.IsNull(index.Mapping);
    }

    [TestMethod]
    [DataRow("alias")]
    [DataRow("mapping")]
    [DataRow("incomplete-count")]
    [DataRow("unrefreshed-change")]
    public async Task RefusesAnUnprovenConcreteEmptyTarget(string cause)
    {
        var token = context.CancellationToken;
        using var data = new PrivateSessionTestData();
        using var index = new SyntheticClothingIndex(SeedGenerator.BenchmarkIndexName);
        var client = index.CreateClient();
        var catalog = AdvancedClothingSeed.Generate(CatalogSeedProfile.Benchmark, token);
        using var mapping = JsonDocument.Parse(client.RequestResponseSerializer.SerializeToString(ClothingIndexMapping.Advanced(catalog)));
        index.Mapping = mapping.RootElement.Clone();
        switch (cause)
        {
            case "alias":
                index.ReturnedIndexName = SeedGenerator.DevelopmentIndexName;
                break;
            case "mapping":
                using (var altered = JsonDocument.Parse(mapping.RootElement.GetRawText().Replace("\"nested\"", "\"object\"", StringComparison.Ordinal)))
                {
                    index.Mapping = altered.RootElement.Clone();
                }

                break;
            case "incomplete-count":
                index.CompleteCount = false;
                break;
            case "unrefreshed-change":
                index.SequenceNumber = 0;
                break;
        }

        var generator = CreateGenerator(data, client, CatalogSeedProfile.Benchmark);
        if (cause is "alias" or "incomplete-count")
        {
            await Assert.ThrowsAsync<HttpRequestException>(() => generator.SeedAsync(token));
        }
        else
        {
            await Assert.ThrowsAsync<InvalidDataException>(() => generator.SeedAsync(token));
        }

        Assert.IsEmpty(index.Requests.Where(IsWrite));
        Assert.IsEmpty(index.Documents);
    }

    [TestMethod]
    public async Task AChangedVariantFailsTheRevisionCheckWithoutRepairingTheIndex()
    {
        var token = context.CancellationToken;
        using var data = new PrivateSessionTestData();
        using var index = new SyntheticClothingIndex(SeedGenerator.BenchmarkIndexName);
        var generator = CreateGenerator(data, index.CreateClient(), CatalogSeedProfile.Benchmark);
        await generator.SeedAsync(token);
        var id = index.Documents.Keys.First();
        var original = index.Documents[id].GetRawText();
        var changed = original.Replace("\"isOnSale\":true", "\"isOnSale\":false", StringComparison.Ordinal)
            .Replace("\"availability\":true", "\"availability\":false", StringComparison.Ordinal);
        Assert.AreNotEqual(original, changed);
        using var modified = JsonDocument.Parse(changed);
        index.Documents[id] = modified.RootElement.Clone();
        index.Requests.Clear();
        await Assert.ThrowsAsync<InvalidDataException>(() => generator.SeedAsync(token));
        Assert.AreEqual(changed, index.Documents[id].GetRawText());
        Assert.IsEmpty(index.Requests.Where(IsWrite));
    }

    [TestMethod]
    public async Task DisabledProfileSkipsSeedAndAdvancedProfileRejectsAnUnapprovedPort()
    {
        var token = context.CancellationToken;
        using var data = new PrivateSessionTestData();
        using var index = new SyntheticClothingIndex(SeedGenerator.ClothingIndexName);
        var client = index.CreateClient();
        using var disabled = CreateHost(data, client, CatalogSeedProfile.Disabled);
        await disabled.StartAsync(token);
        await disabled.StopAsync(token);
        using var invalid = CreateHost(data, client, CatalogSeedProfile.Development, "https://127.0.0.1:9202");
        await Assert.ThrowsAsync<OptionsValidationException>(() => invalid.StartAsync(token));
        Assert.IsEmpty(index.Requests);
    }

    [TestMethod]
    [DataRow("clothing-search.hu.v1.json")]
    [DataRow("clothing-extraction.hu.v1.json")]
    public async Task PreservesTheFiveV1DocumentsAndAllExistingFixtureExpectations(string file)
    {
        var token = context.CancellationToken;
        using var data = new PrivateSessionTestData();
        using var index = new SyntheticClothingIndex(SeedGenerator.ClothingIndexName);
        var client = index.CreateClient();
        var generator = CreateGenerator(data, client, CatalogSeedProfile.Legacy);
        await generator.SeedAsync(token);
        CollectionAssert.AreEquivalent(new[] { "DEMO-01", "DEMO-02", "DEMO-03", "DEMO-04", "DEMO-05" }, index.Documents.Keys.ToArray());
        index.Requests.Clear();
        await generator.SeedAsync(token);
        Assert.IsEmpty(index.Requests.Where(IsWrite));

        var catalog = new ClothingProductSearch(client, SeedGenerator.ClothingIndexName, SyntheticClothingIndex.ClusterName,
            SyntheticClothingIndex.ClusterUuid, true, NullLogger<ClothingProductSearch>.Instance);
        var content = await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "BenchmarkFixtures", file), token);
        using var dataset = JsonDocument.Parse(content);
        var cases = dataset.RootElement.GetProperty("Cases");
        Assert.AreEqual(6, cases.GetArrayLength());
        foreach (var item in cases.EnumerateArray())
        {
            var id = item.GetProperty("Id").GetString() ?? throw new JsonException("Fixture ID is missing.");
            var conditions = ReadFixtureConditions(item, id);
            var expected = item.TryGetProperty("ExpectedExtraction", out var extraction)
                ? extraction.GetProperty("MatchedIds") : item.GetProperty("ExpectedIds");
            var matched = await catalog.FindAsync(conditions, token);
            CollectionAssert.AreEqual(expected.EnumerateArray().Select(entry => entry.GetString()).ToArray(),
                matched.Select(product => product.ProductId).ToArray(), id);
        }

        Assert.HasCount(6, index.Requests.Where(request => request == (HttpMethod.Post, $"/{SeedGenerator.ClothingIndexName}/_search")));
    }

    private static IReadOnlyList<ExtractionConditionDto> ReadFixtureConditions(JsonElement item, string id)
    {
        if (item.TryGetProperty("ExpectedExtraction", out var extraction))
        {
            return extraction.GetProperty("Conditions").EnumerateArray().Select(condition => new ExtractionConditionDto(
                Enum.Parse<ExtractionConditionKind>(condition.GetProperty("Kind").GetString()!, ignoreCase: true),
                condition.GetProperty("Field").GetString()!, condition.GetProperty("Value").GetString()!)).ToArray();
        }

        var (brand, productType, color, size) = id switch
        {
            "black-nike-xl" => ("Nike", "póló", "fekete", "XL"),
            "black-nike-l" => ("Nike", "póló", "fekete", "L"),
            "black-adidas-xl" => ("Adidas", "póló", "fekete", "XL"),
            "nike-hoodie-xl" => ("Nike", "kapucnis pulóver", "fekete", "XL"),
            "nike-xl-any-color" => ("Nike", "póló", null, "XL"),
            "no-orange-xl" => ("Nike", "póló", "narancssárga", "XL"),
            _ => throw new AssertFailedException($"Missing synthetic conditions for fixture {id}.")
        };
        var conditions = new List<ExtractionConditionDto>
        {
            new(ExtractionConditionKind.Required, ClothingFields.Brand, brand),
            new(ExtractionConditionKind.Required, ClothingFields.ProductType, productType),
            new(ExtractionConditionKind.Required, ClothingFields.Audience, "férfi"),
            new(ExtractionConditionKind.Required, ClothingFields.Size, size)
        };
        if (color is not null)
        {
            conditions.Add(new ExtractionConditionDto(ExtractionConditionKind.Required, ClothingFields.Color, color));
        }

        return conditions;
    }

    private static IHost CreateHost(PrivateSessionTestData data, ElasticsearchClient client, CatalogSeedProfile profile,
        string endpoint = "https://127.0.0.1:9201")
    {
        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { DisableDefaults = true });
        builder.Services.AddLogging();
        builder.Services.AddSingleton(data.Paths);
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Elasticsearch:Enabled"] = "true",
            ["Elasticsearch:Endpoint"] = endpoint,
            ["Elasticsearch:ClusterName"] = SyntheticClothingIndex.ClusterName,
            ["Elasticsearch:ClusterUuid"] = SyntheticClothingIndex.ClusterUuid,
            ["Elasticsearch:CertificateSha256"] = new string('A', 64),
            ["Elasticsearch:AuthenticationType"] = "ApiKey",
            ["Elasticsearch:RequestTimeoutSeconds"] = "5",
            ["Elasticsearch:CatalogSeedProfile"] = profile.ToString(),
            ["Elasticsearch:Indices:ClothingProducts"] = SeedGenerator.ClothingIndexName
        });
        ElasticsearchRegistration.Register(builder.Services, builder.Configuration);
        builder.Services.AddSingleton(client);
        return builder.Build();
    }

    private static SeedGenerator CreateGenerator(PrivateSessionTestData data, ElasticsearchClient client, CatalogSeedProfile profile) =>
        new(client, SeedGenerator.IndexFor(profile) ?? SeedGenerator.ClothingIndexName, SyntheticClothingIndex.ClusterName,
            SyntheticClothingIndex.ClusterUuid, true, Path.Combine(data.Paths.RootPath, "seed.lock"), NullLogger<SeedGenerator>.Instance, profile);

    private static bool IsWrite((HttpMethod Method, string Path) request) =>
        request.Method == HttpMethod.Put || request.Path.EndsWith("/_bulk", StringComparison.Ordinal);
}
