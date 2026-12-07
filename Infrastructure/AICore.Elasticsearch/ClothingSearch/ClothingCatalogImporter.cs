namespace AICore.Elasticsearch.ClothingSearch;

public sealed class ClothingCatalogImporter(ElasticsearchClient client, string clothingIndex)
{
    private const string AnalyzedProductType = "text";

    public async Task ImportAsync(IReadOnlyList<ClothingProduct> products, CancellationToken cancellationToken)
    {
        if (products.Count == 0)
        {
            throw new InvalidDataException("The clothing catalog must contain at least one product.");
        }

        // The import has no entry limit, and the bulk response must retain submission order.
        var knownIds = new HashSet<string>(products.Count, StringComparer.Ordinal);
        var identifiers = new List<string>(products.Count);
        var operations = new BulkOperationsCollection();
        foreach (var product in products)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!HasValidProductData(product))
            {
                throw new InvalidDataException("The clothing catalog contains an invalid product ID or field value.");
            }

            if (!knownIds.Add(product.ProductId))
            {
                throw new InvalidDataException("The clothing catalog contains a duplicate product ID.");
            }

            identifiers.Add(product.ProductId);
            operations.Add(new BulkCreateOperation<ClothingProduct>(product) { Id = product.ProductId });
        }

        BulkResponse bulk;
        try
        {
            await EnsureIndexAsync(cancellationToken);
            bulk = await client.BulkAsync(new BulkRequest(clothingIndex) { Operations = operations, Refresh = Refresh.WaitFor }, cancellationToken);
        }
        catch (UnsupportedProductException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            throw new HttpRequestException(ElasticsearchResponses.UnsupportedProductMessage);
        }

        cancellationToken.ThrowIfCancellationRequested();
        if (bulk.ApiCallDetails?.HasSuccessfulStatusCode != true)
        {
            bulk.EnsureSuccess(cancellationToken);
        }

        if (bulk.Items is not { } items || !items.Select(item => item.Id).SequenceEqual(identifiers)
            || items.Any(item => item.Index != clothingIndex || item is not ({ Status: (int)HttpStatusCode.Created, Error: null }
                or { Status: (int)HttpStatusCode.Conflict, Error.Type: "version_conflict_engine_exception" })))
        {
            throw new HttpRequestException("Elasticsearch could not import all clothing products.");
        }
    }

    private async Task EnsureIndexAsync(CancellationToken cancellationToken)
    {
        var exists = await client.Indices.ExistsAsync(clothingIndex, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        if (exists.ApiCallDetails?.HttpStatusCode == (int)HttpStatusCode.NotFound)
        {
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
                Settings = new IndexSettings { NumberOfShards = 1, NumberOfReplicas = 0 }
            }, cancellationToken);
            if (created.ElasticsearchServerError?.Error?.Type != "resource_already_exists_exception")
            {
                created.EnsureSuccess(cancellationToken);
                if (!created.Acknowledged || !created.ShardsAcknowledged)
                {
                    throw new HttpRequestException("Elasticsearch did not acknowledge the clothing index and its shard.");
                }
            }
        }
        else
        {
            exists.EnsureSuccess(cancellationToken);
        }

        var mapping = await client.Indices.GetMappingAsync(new GetMappingRequest(clothingIndex), cancellationToken);
        mapping.EnsureSuccess(cancellationToken);
        if (mapping.Mappings.Count != 1 || !mapping.Mappings.TryGetValue(clothingIndex, out var index)
            || index.Mappings.Properties is not { } indexProperties)
        {
            throw new HttpRequestException("The configured clothing index must be a concrete index.");
        }

        foreach (var field in ClothingFields.Filterable.Append(ClothingFields.ProductId))
        {
            if (!indexProperties.TryGetProperty<KeywordProperty>(field, out var keyword)
                || (field == ClothingFields.ProductType && keyword.Fields?.TryGetProperty<TextProperty>(AnalyzedProductType, out _) != true))
            {
                throw new HttpRequestException("The clothing index mapping does not support the catalog fields.");
            }
        }
    }

    private static bool HasValidProductData(ClothingProduct? product) => product is not null
        && !string.IsNullOrWhiteSpace(product.ProductId)
        && !product.ProductId.Any(character => char.IsWhiteSpace(character) || char.IsControl(character) || character == ',')
        && ClothingFields.IsValidFacetValue(product.Brand)
        && ClothingFields.IsValidFacetValue(product.ProductType)
        && ClothingFields.IsValidFacetValue(product.Audience)
        && ClothingFields.IsValidFacetValue(product.Color)
        && ClothingFields.IsValidFacetValue(product.Size);
}
