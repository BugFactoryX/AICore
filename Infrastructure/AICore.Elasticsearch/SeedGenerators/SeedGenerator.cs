namespace AICore.Elasticsearch.SeedGenerators;

public sealed class SeedGenerator(ElasticsearchClient client, string clothingIndex, string? clusterName, string? clusterUuid,
    bool enabled, string leasePath, ILogger<SeedGenerator> logger, CatalogSeedProfile profile) : ISeedGenerator
{
    public const string ClothingIndexName = ElasticsearchOptions.LegacyClothingIndexName;
    public const string DevelopmentIndexName = "iacore-clothing-products-v2";
    public const string BenchmarkIndexName = ElasticsearchOptions.BenchmarkClothingIndexName;
    private const string IndexAlreadyExists = "resource_already_exists_exception";
    private const string DocumentAlreadyExists = "version_conflict_engine_exception";
    private const string NoPipeline = "_none";
    private const int VerificationBatchSize = 100;
    private static readonly TimeSpan LeaseTimeout = TimeSpan.FromSeconds(45);
    private static readonly TimeSpan PollDelay = TimeSpan.FromMilliseconds(250);
    private static readonly TimeSpan RefreshTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan LocalStartupTimeout = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan LocalIndexCreationTimeout = TimeSpan.FromSeconds(60);

    public SeedGenerator(ElasticsearchClient client, string clothingIndex, string clusterName, string clusterUuid,
        bool enabled, string leasePath, ILogger<SeedGenerator> logger)
        : this(client, clothingIndex, clusterName, clusterUuid, enabled, leasePath, logger, CatalogSeedProfile.Legacy)
    {
    }

    public static string? IndexFor(CatalogSeedProfile seedProfile) => seedProfile switch
    {
        CatalogSeedProfile.Legacy => ClothingIndexName,
        CatalogSeedProfile.Development => DevelopmentIndexName,
        CatalogSeedProfile.Benchmark => BenchmarkIndexName,
        CatalogSeedProfile.Disabled => null,
        _ => throw new ArgumentOutOfRangeException(nameof(seedProfile))
    };

    public async Task SeedAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!enabled || profile == CatalogSeedProfile.Disabled)
        {
            return;
        }

        if (!string.Equals(clothingIndex, IndexFor(profile), StringComparison.Ordinal))
        {
            throw new InvalidOperationException("The startup seed index does not match the selected AICore catalog profile.");
        }

        try
        {
            logger.LogInformation("Checking AICore Elasticsearch instance identity.");
            var local = clusterName is null && clusterUuid is null;
            var instance = local ? await WaitForLocalInstanceAsync(cancellationToken)
                : await client.VerifyInstanceAsync(clusterName, clusterUuid, cancellationToken);
            if (local && !await AllowsLocalSeedAsync(cancellationToken))
            {
                var existing = await ReadIndexAsync(cancellationToken);
                ClothingIndexMapping.ValidateLegacy(existing.Properties);
                logger.LogInformation("Using local Elasticsearch index {IndexName} read-only.", clothingIndex);
                return;
            }

            await using var lease = await AcquireLeaseAsync(cancellationToken);
            logger.LogInformation("Verified AICore Elasticsearch cluster {ClusterName}. Seed generation started for {IndexName}.",
                instance.Name, clothingIndex);
            if (profile == CatalogSeedProfile.Legacy)
            {
                await SeedLegacyAsync(instance, local, cancellationToken);
            }
            else
            {
                await SeedAdvancedAsync(instance, cancellationToken);
            }
        }
        catch (UnsupportedProductException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            throw new HttpRequestException(ElasticsearchResponses.UnsupportedProductMessage);
        }
        catch (UnexpectedTransportException exception) when (exception.GetBaseException() is OperationCanceledException or TimeoutException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            throw new TimeoutException("Elasticsearch seed generation exceeded the request timeout.");
        }
    }

    private async Task<(string Name, string Uuid)> WaitForLocalInstanceAsync(CancellationToken cancellationToken)
    {
        using var readiness = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        readiness.CancelAfter(LocalStartupTimeout);
        try
        {
            while (true)
            {
                try
                {
                    return await client.VerifyInstanceAsync(null, null, readiness.Token);
                }
                catch (Exception exception) when (exception is TimeoutException
                    or HttpRequestException { StatusCode: null or HttpStatusCode.ServiceUnavailable }
                    or UnexpectedTransportException { InnerException: HttpRequestException })
                {
                    await Task.Delay(TimeSpan.FromSeconds(1), readiness.Token);
                }
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException("Local Elasticsearch did not become ready.");
        }
    }

    private async Task<bool> AllowsLocalSeedAsync(CancellationToken cancellationToken)
    {
        if (profile != CatalogSeedProfile.Legacy)
        {
            throw new InvalidOperationException("The selected catalog requires protected Elasticsearch.");
        }

        var result = await client.ReadWireAsync<LocalNodes>(
            "/_nodes?filter_path=_nodes,nodes.*.attributes.aicore_legacy_seed", cancellationToken);
        return result.Counts is { Total: 1, Successful: 1, Failed: 0 }
            && result.Nodes is { Count: 1 }
            && result.Nodes.Values.Single().Attributes?.AicoreLegacySeed == "enabled";
    }

    private async Task SeedLegacyAsync((string Name, string Uuid) instance, bool local, CancellationToken cancellationToken)
    {
        var index = await EnsureIndexAsync(ClothingIndexMapping.Legacy(local), instance, cancellationToken);
        ClothingIndexMapping.ValidateLegacy(index.Properties);
        if (local && !HasLocalSeedMarker(index.Mapping))
        {
            logger.LogInformation("Using existing local index {IndexName} read-only. Its mapping has no AICore seed marker.", clothingIndex);
            return;
        }

        var products = BuildSeedProducts();
        var count = await CountAsync(cancellationToken);
        var seeded = await CheckSeedProductsAsync(products, cancellationToken);
        if (count > 0 || seeded)
        {
            if (seeded && count < products.Count)
            {
                count = await WaitForVisibleSeedAsync(products.Count, cancellationToken);
            }

            logger.LogInformation("Seed skipped for {IndexName} because it already contains {DocumentCount} documents.",
                clothingIndex, count);
            return;
        }

        if (local)
        {
            var revision = await client.ReadIndexRevisionAsync(clothingIndex, cancellationToken);
            if (string.IsNullOrEmpty(index.Uuid) || revision.IndexUuid != index.Uuid || revision.MaximumSequenceNumber != -1)
            {
                throw new InvalidDataException("Local seed requires the same concrete clothing index with no previous writes.");
            }
        }

        await VerifyWriteTargetAsync(instance, cancellationToken);
        await CreateProductsAsync(products, product => product.ProductId, cancellationToken);
        var visible = await WaitForVisibleSeedAsync(products.Count, cancellationToken);
        if (!await CheckSeedProductsAsync(products, cancellationToken))
        {
            throw new InvalidDataException("The clothing catalog did not contain the approved demo documents after seeding.");
        }

        logger.LogInformation("The clothing catalog has {DocumentCount} searchable documents.", visible);
    }

    private async Task SeedAdvancedAsync((string Name, string Uuid) instance, CancellationToken cancellationToken)
    {
        var permissions = await client.Security.HasPrivilegesAsync(new HasPrivilegesRequest
        {
            Cluster = [ClusterPrivilege.Monitor],
            Index =
            [
                new IndexPrivilegesCheck { Names = ClothingIndexName, Privileges = [IndexPrivilege.Read, IndexPrivilege.Monitor] },
                new IndexPrivilegesCheck
                {
                    Names = clothingIndex,
                    Privileges = [IndexPrivilege.CreateIndex, IndexPrivilege.CreateDoc, IndexPrivilege.Read,
                        IndexPrivilege.ViewIndexMetadata, IndexPrivilege.Monitor]
                }
            ]
        }, cancellationToken);
        permissions.EnsureSuccess(cancellationToken);
        if (!permissions.HasAllRequested)
        {
            throw new HttpRequestException("The Elasticsearch key lacks the rights for the selected catalog profile.", null, HttpStatusCode.Forbidden);
        }

        var catalog = AdvancedClothingSeed.Generate(profile, cancellationToken);
        var expectedMapping = ClothingIndexMapping.Advanced(catalog);
        var index = await EnsureIndexAsync(expectedMapping, instance, cancellationToken);
        using var expected = JsonDocument.Parse(client.RequestResponseSerializer.SerializeToString(expectedMapping));
        using var actual = JsonDocument.Parse(client.RequestResponseSerializer.SerializeToString(index.Mapping));
        if (string.IsNullOrEmpty(index.Uuid) || !JsonElement.DeepEquals(expected.RootElement, actual.RootElement))
        {
            throw new InvalidDataException("The concrete clothing index mapping or catalog metadata differs from the selected profile.");
        }

        var count = await CountAsync(cancellationToken);
        await client.VerifyInstanceAsync(clusterName, clusterUuid, cancellationToken);
        var revision = await client.ReadIndexRevisionAsync(clothingIndex, cancellationToken);
        if (!string.Equals(index.Uuid, revision.IndexUuid, StringComparison.Ordinal))
        {
            throw new InvalidDataException("The concrete clothing index identity changed during seed verification.");
        }

        if (count == 0)
        {
            // Count is near-real-time. A pristine sequence also rules out unrefreshed writes.
            if (revision.MaximumSequenceNumber != -1)
            {
                throw new InvalidDataException("The empty clothing index has previous writes. The index was preserved for review.");
            }

            await CreateProductsAsync(catalog.Products, product => product.ProductId, cancellationToken);
            count = await WaitForVisibleSeedAsync(catalog.Products.Count, cancellationToken);
            revision = await client.ReadIndexRevisionAsync(clothingIndex, cancellationToken);
        }

        if (count != catalog.Products.Count || revision.IndexUuid != index.Uuid)
        {
            throw new InvalidDataException("The clothing catalog has partial or unexpected data. The index was preserved for review.");
        }

        await VerifyAdvancedDocumentsAsync(catalog.Products, cancellationToken);
        if (await client.ReadIndexRevisionAsync(clothingIndex, cancellationToken) != revision)
        {
            throw new InvalidDataException("The clothing catalog changed during revision verification.");
        }

        logger.LogInformation("Verified {Profile} clothing catalog {IndexName} with revision {CatalogRevision} and {DocumentCount} product families.",
            profile, clothingIndex, catalog.Revision, count);
    }

    private async Task VerifyAdvancedDocumentsAsync(IReadOnlyList<ClothingProductFamily> products, CancellationToken cancellationToken)
    {
        foreach (var batch in products.Chunk(VerificationBatchSize))
        {
            var response = await client.MultiGetAsync<JsonElement>(new MultiGetRequest(clothingIndex)
            {
                Ids = batch.Select(product => product.ProductId).ToArray()
            }, cancellationToken);
            response.EnsureSuccess(cancellationToken);
            if (response.Docs.Count != batch.Length || !response.Docs.Zip(batch).All(pair => pair.First.Match(
                document => document is { Found: true, Source.ValueKind: JsonValueKind.Object }
                    && document.Index == clothingIndex && document.Id == pair.Second.ProductId
                    && AdvancedClothingSeed.Matches(pair.Second, document.Source),
                _ => false)))
            {
                throw new InvalidDataException("The stored clothing documents differ from the expected catalog revision.");
            }
        }
    }

    private async Task<FileStream> AcquireLeaseAsync(CancellationToken cancellationToken)
    {
        var started = Stopwatch.GetTimestamp();
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            LocalDataAccess.ValidateFile(leasePath);
            try
            {
                var options = new FileStreamOptions { Mode = FileMode.OpenOrCreate, Access = FileAccess.ReadWrite, Share = FileShare.None };
                if (!OperatingSystem.IsWindows())
                {
                    options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
                }

                return new FileStream(leasePath, options);
            }
            catch (IOException exception) when (LocalDataAccess.IsSharingViolation(exception))
            {
                if (Stopwatch.GetElapsedTime(started) >= LeaseTimeout)
                {
                    throw new TimeoutException("Timed out waiting for the local Elasticsearch seed lock.", exception);
                }

                await Task.Delay(PollDelay, cancellationToken);
            }
        }
    }

    private async Task<long> CountAsync(CancellationToken cancellationToken)
    {
        var result = await client.ReadWireAsync<CatalogCount>($"/{clothingIndex}/_count", cancellationToken);
        if (result.Count is not { } count || count < 0 || result.Shards is not { Total: > 0, Failed: 0 } shards
            || shards.Successful != shards.Total)
        {
            throw new HttpRequestException("Elasticsearch did not return a complete clothing index count.");
        }

        return count;
    }

    private async Task<bool> CheckSeedProductsAsync(IReadOnlyList<ClothingProduct> products, CancellationToken cancellationToken)
    {
        var found = 0;
        foreach (var product in products)
        {
            var result = await client.GetAsync<ClothingProduct>(new GetRequest(clothingIndex, product.ProductId), cancellationToken);
            if (result.ApiCallDetails?.HttpStatusCode == (int)HttpStatusCode.NotFound && !result.Found)
            {
                continue;
            }

            result.EnsureSuccess(cancellationToken);
            if (!result.Found || result.Index != clothingIndex || result.Source != product)
            {
                throw new InvalidDataException("A clothing seed document differs from the approved demo data. The index was preserved.");
            }

            found++;
        }

        if (found != 0 && found != products.Count)
        {
            throw new InvalidDataException("The clothing catalog contains a partial seed. The index was preserved for review.");
        }

        return found == products.Count;
    }

    private async Task<long> WaitForVisibleSeedAsync(int productCount, CancellationToken cancellationToken)
    {
        var started = Stopwatch.GetTimestamp();
        while (true)
        {
            var count = await CountAsync(cancellationToken);
            if (count >= productCount)
            {
                return count;
            }

            if (Stopwatch.GetElapsedTime(started) >= RefreshTimeout)
            {
                throw new TimeoutException("The created clothing documents did not become visible to search.");
            }

            await Task.Delay(PollDelay, cancellationToken);
        }
    }

    private async Task<(TypeMapping Mapping, Properties Properties, string? Uuid)> EnsureIndexAsync(TypeMapping expectedMapping,
        (string Name, string Uuid) instance, CancellationToken cancellationToken)
    {
        var exists = await client.Indices.ExistsAsync(clothingIndex, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        if (exists.ApiCallDetails?.HttpStatusCode == (int)HttpStatusCode.NotFound)
        {
            await VerifyWriteTargetAsync(instance, cancellationToken);
            var local = clusterName is null && clusterUuid is null;
            try
            {
                await CreateIndexAsync(expectedMapping, local, cancellationToken);
            }
            catch (Exception exception) when (local && !cancellationToken.IsCancellationRequested
                && (exception is TimeoutException
                    || exception is UnexpectedTransportException && exception.GetBaseException() is OperationCanceledException or TimeoutException))
            {
                await VerifyWriteTargetAsync(instance, cancellationToken);
                var existing = await ReadIndexAsync(cancellationToken);
                if (!HasLocalSeedMarker(existing.Mapping) || string.IsNullOrEmpty(existing.Uuid))
                {
                    throw new InvalidDataException("The unconfirmed index was not identified as the owned local clothing catalog.", exception);
                }

                return existing;
            }
        }
        else
        {
            exists.EnsureSuccess(cancellationToken);
        }

        return await ReadIndexAsync(cancellationToken);
    }

    private async Task<(TypeMapping Mapping, Properties Properties, string? Uuid)> ReadIndexAsync(CancellationToken cancellationToken)
    {
        var mapping = await client.Indices.GetAsync(new GetIndexRequest(clothingIndex), cancellationToken);
        mapping.EnsureSuccess(cancellationToken);
        if (mapping.Indices.Count != 1 || !mapping.Indices.TryGetValue(clothingIndex, out var index)
            || index.Mappings is not { Dynamic: DynamicMapping.Strict, Properties: { } indexProperties } indexMapping)
        {
            throw new HttpRequestException("The configured clothing index must be a concrete index with a strict mapping.");
        }

        if (index.Settings is not { } settings || (settings.Index?.FinalPipeline ?? settings.FinalPipeline) is not (null or NoPipeline))
        {
            throw new HttpRequestException("The clothing seed requires an index without a final ingest pipeline.");
        }

        return (indexMapping, indexProperties, settings.Index?.Uuid ?? settings.Uuid);
    }

    private static bool HasLocalSeedMarker(TypeMapping mapping) => mapping.Meta is { } metadata
        && metadata.TryGetValue(ClothingIndexMapping.LocalSeedMetadata, out var owner)
        && owner?.ToString() == ClothingIndexMapping.LocalSeedRevision;

    private async Task CreateIndexAsync(TypeMapping mapping, bool local, CancellationToken cancellationToken)
    {
        var request = new CreateIndexRequest(clothingIndex)
        {
            Mappings = mapping,
            Settings = new IndexSettings { NumberOfShards = 1, NumberOfReplicas = 0, FinalPipeline = NoPipeline }
        };
        if (local)
        {
            request.RequestConfiguration = new RequestConfiguration { RequestTimeout = LocalIndexCreationTimeout };
        }

        var created = await client.Indices.CreateAsync(request, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();

        if (created.ElasticsearchServerError?.Error?.Type == IndexAlreadyExists)
        {
            return;
        }

        created.EnsureSuccess(cancellationToken);
        if (!created.Acknowledged || !created.ShardsAcknowledged)
        {
            if (local)
            {
                throw new TimeoutException("Elasticsearch did not acknowledge the local clothing index and its shard.");
            }

            throw new HttpRequestException("Elasticsearch did not acknowledge the clothing index and its shard.");
        }

        logger.LogInformation("Created Elasticsearch index {IndexName}.", clothingIndex);
    }

    private async Task VerifyWriteTargetAsync((string Name, string Uuid) instance, CancellationToken cancellationToken)
    {
        await client.VerifyInstanceAsync(instance.Name, instance.Uuid, cancellationToken);
        if (clusterName is null && clusterUuid is null && !await AllowsLocalSeedAsync(cancellationToken))
        {
            throw new InvalidDataException("Local Elasticsearch no longer confirms the single-node seed authorization.");
        }
    }

    private sealed record LocalNodes([property: JsonPropertyName("_nodes")] NodeCounts? Counts, Dictionary<string, LocalNode>? Nodes);
    private sealed record NodeCounts(int? Total, int? Successful, int? Failed);
    private sealed record LocalNode(NodeAttributes? Attributes);
    private sealed record NodeAttributes(string? AicoreLegacySeed);

    private async Task CreateProductsAsync<TProduct>(IReadOnlyList<TProduct> products, Func<TProduct, string> productId,
        CancellationToken cancellationToken)
    {
        var operations = new BulkOperationsCollection();
        foreach (var product in products)
        {
            operations.Add(new BulkCreateOperation<TProduct>(product) { Id = productId(product) });
        }

        var bulk = await client.BulkAsync(new BulkRequest(clothingIndex)
        {
            Operations = operations,
            Pipeline = NoPipeline
        }, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        if (bulk.ApiCallDetails?.HasSuccessfulStatusCode != true)
        {
            bulk.EnsureSuccess(cancellationToken);
        }

        if (bulk.Items is not { } items || !items.Select(item => item.Id).SequenceEqual(products.Select(productId))
            || items.Any(item => item.Index != clothingIndex || item is not ({ Status: (int)HttpStatusCode.Created, Error: null }
                or { Status: (int)HttpStatusCode.Conflict, Error.Type: DocumentAlreadyExists })))
        {
            throw new HttpRequestException("Elasticsearch could not seed all clothing products.");
        }

        logger.LogInformation("Seeded {ProductCount} clothing products in {IndexName}.",
            items.Count(item => item.Status == (int)HttpStatusCode.Created), clothingIndex);
    }

    private static IReadOnlyList<ClothingProduct> BuildSeedProducts() =>
    [
        new("DEMO-01", "Nike", "póló", "férfi", "fekete", "XL"),
        new("DEMO-02", "Nike", "póló", "férfi", "fekete", "L"),
        new("DEMO-03", "Adidas", "póló", "férfi", "fekete", "XL"),
        new("DEMO-04", "Nike", "kapucnis pulóver", "férfi", "fekete", "XL"),
        new("DEMO-05", "Nike", "póló", "férfi", "fehér", "XL")
    ];

    private sealed record CatalogCount(long? Count, [property: JsonPropertyName("_shards")] CountShards? Shards);
    private sealed record CountShards(int? Total, int? Successful, int? Failed);
}
