namespace AICore.Elasticsearch.SeedGenerators;

public sealed class SeedGenerator(ElasticsearchClient client, string clothingIndex, string clusterName, string clusterUuid,
    bool enabled, string leasePath, ILogger<SeedGenerator> logger) : ISeedGenerator
{
    public const string ClothingIndexName = "iacore-clothing-products-v1";
    private const string AnalyzedProductType = "text";
    private const string IndexAlreadyExists = "resource_already_exists_exception";
    private const string DocumentAlreadyExists = "version_conflict_engine_exception";
    private const string NoPipeline = "_none";
    private static readonly TimeSpan LeaseTimeout = TimeSpan.FromSeconds(45);
    private static readonly TimeSpan PollDelay = TimeSpan.FromMilliseconds(250);
    private static readonly TimeSpan RefreshTimeout = TimeSpan.FromSeconds(10);

    public async Task SeedAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!enabled)
        {
            return;
        }

        if (!string.Equals(clothingIndex, ClothingIndexName, StringComparison.Ordinal))
        {
            throw new InvalidOperationException("The startup seed requires the dedicated AICore clothing index.");
        }

        try
        {
            await using var lease = await AcquireLeaseAsync(cancellationToken);
            logger.LogInformation("Checking AICore Elasticsearch instance identity.");
            await client.VerifyInstanceAsync(clusterName, clusterUuid, cancellationToken);
            logger.LogInformation("Verified AICore Elasticsearch cluster {ClusterName}. Seed generation started for {IndexName}.",
                clusterName, clothingIndex);
            await EnsureIndexAsync(cancellationToken);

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

            await client.VerifyInstanceAsync(clusterName, clusterUuid, cancellationToken);
            await CreateProductsAsync(products, cancellationToken);
            var visible = await WaitForVisibleSeedAsync(products.Count, cancellationToken);
            logger.LogInformation("The clothing catalog has {DocumentCount} searchable documents.", visible);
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

    private async Task EnsureIndexAsync(CancellationToken cancellationToken)
    {
        var exists = await client.Indices.ExistsAsync(clothingIndex, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        if (exists.ApiCallDetails?.HttpStatusCode == (int)HttpStatusCode.NotFound)
        {
            await CreateIndexAsync(cancellationToken);
        }
        else
        {
            exists.EnsureSuccess(cancellationToken);
        }

        var mapping = await client.Indices.GetAsync(new GetIndexRequest(clothingIndex), cancellationToken);
        mapping.EnsureSuccess(cancellationToken);
        if (mapping.Indices.Count != 1 || !mapping.Indices.TryGetValue(clothingIndex, out var index)
            || index.Mappings is not { Dynamic: DynamicMapping.Strict, Properties: { } indexProperties })
        {
            throw new HttpRequestException("The configured clothing index must be a concrete index with a strict mapping.");
        }

        if (index.Settings is not { } settings || (settings.Index?.FinalPipeline ?? settings.FinalPipeline) is not (null or NoPipeline))
        {
            throw new HttpRequestException("The clothing seed requires an index without a final ingest pipeline.");
        }

        foreach (var field in ClothingFields.Filterable.Append(ClothingFields.ProductId))
        {
            if (!indexProperties.TryGetProperty<KeywordProperty>(field, out var keyword)
                || keyword.Index == false || keyword.Normalizer is not null || keyword.IgnoreAbove is < ClothingFields.MaxFacetValueLength
                || (keyword.DocValues is { } docValues && !docValues.Match(enabled => enabled, _ => true))
                || (field == ClothingFields.ProductType && keyword.Fields?.TryGetProperty<TextProperty>(AnalyzedProductType, out _) != true))
            {
                throw new HttpRequestException("The clothing index mapping does not support the catalog fields.");
            }
        }
    }

    private async Task CreateIndexAsync(CancellationToken cancellationToken)
    {
        await client.VerifyInstanceAsync(clusterName, clusterUuid, cancellationToken);
        var properties = new Properties { { ClothingFields.ProductId, new KeywordProperty() } };
        foreach (var field in ClothingFields.Filterable)
        {
            var property = new KeywordProperty();
            if (field == ClothingFields.ProductType)
            {
                property.Fields = new Properties { { AnalyzedProductType, new TextProperty() } };
            }

            properties.Add(field, property);
        }

        var created = await client.Indices.CreateAsync(new CreateIndexRequest(clothingIndex)
        {
            Mappings = new TypeMapping { Dynamic = DynamicMapping.Strict, Properties = properties },
            Settings = new IndexSettings { NumberOfShards = 1, NumberOfReplicas = 0, FinalPipeline = NoPipeline }
        }, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();

        if (created.ElasticsearchServerError?.Error?.Type == IndexAlreadyExists)
        {
            return;
        }

        created.EnsureSuccess(cancellationToken);
        if (!created.Acknowledged || !created.ShardsAcknowledged)
        {
            throw new HttpRequestException("Elasticsearch did not acknowledge the clothing index and its shard.");
        }

        logger.LogInformation("Created Elasticsearch index {IndexName}.", clothingIndex);
    }

    private async Task CreateProductsAsync(IReadOnlyList<ClothingProduct> products, CancellationToken cancellationToken)
    {
        var operations = new BulkOperationsCollection();
        foreach (var product in products)
        {
            operations.Add(new BulkCreateOperation<ClothingProduct>(product) { Id = product.ProductId });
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

        if (bulk.Items is not { } items || !items.Select(item => item.Id).SequenceEqual(products.Select(product => product.ProductId))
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
