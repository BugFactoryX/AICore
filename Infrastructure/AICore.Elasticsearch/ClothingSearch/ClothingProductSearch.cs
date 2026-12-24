namespace AICore.Elasticsearch.ClothingSearch;

public sealed class ClothingProductSearch(ElasticsearchClient client, string clothingIndex, string? clusterName,
    string? clusterUuid, bool enabled, ILogger<ClothingProductSearch> logger, bool advancedCatalog = false) : IClothingProductSearch
{
    private const int ResultLimit = 20;
    private const int FacetLimit = 128;
    private const int MaximumResultWindow = 10_000;

    public bool UsesAdvancedCatalog => advancedCatalog;

    public async Task<ClothingCatalogRevisionDto?> GetRevisionAsync(CancellationToken cancellationToken) =>
        enabled ? await ReadRevisionAsync(cancellationToken) : null;

    public async Task<IReadOnlyList<ClothingFacet>> GetFacetsAsync(CancellationToken cancellationToken)
    {
        // The SDK represents named aggregations as a dictionary in the request protocol.
        var aggregations = ClothingFields.Filterable.ToDictionary(field => field,
            field => (Aggregation)new TermsAggregation { Field = field, Size = FacetLimit }, StringComparer.Ordinal);
        var (response, _) = await SearchAsync<ClothingProduct>(new SearchRequest(clothingIndex) { Size = 0, Aggregations = aggregations },
            nameof(GetFacetsAsync), cancellationToken);
        var facets = new List<ClothingFacet>();
        foreach (var field in ClothingFields.Filterable)
        {
            if (response.Aggregations?.GetStringTerms(field) is not { SumOtherDocCount: 0 } terms)
            {
                throw new HttpRequestException("Elasticsearch did not return a complete clothing vocabulary.");
            }

            var values = new List<string>(terms.Buckets.Count);
            foreach (var bucket in terms.Buckets)
            {
                if (!bucket.Key.TryGetString(out var value) || !ClothingFields.IsValidFacetValue(value))
                {
                    throw new HttpRequestException("Elasticsearch returned an invalid clothing facet value.");
                }

                values.Add(value);
            }

            facets.Add(new ClothingFacet(field, values));
        }

        return facets;
    }

    public async Task<IReadOnlyList<ClothingProduct>> FindAsync(IReadOnlyList<ExtractionConditionDto> conditions,
        CancellationToken cancellationToken)
    {
        var filter = new List<Query>();
        var should = new List<Query>();
        var mustNot = new List<Query>();
        foreach (var condition in conditions)
        {
            if (!ClothingFields.Filterable.Contains(condition.Field, StringComparer.Ordinal))
            {
                throw new ArgumentException("Unknown clothing search field.", nameof(conditions));
            }

            var term = new TermQuery(condition.Field, condition.Value);
            switch (condition.Kind)
            {
                case ExtractionConditionKind.Required:
                    filter.Add(term);
                    break;
                case ExtractionConditionKind.Preferred:
                    should.Add(new ConstantScoreQuery { Filter = term });
                    break;
                case ExtractionConditionKind.Excluded:
                    mustNot.Add(term);
                    break;
                default:
                    throw new ArgumentException("Unknown clothing search condition.", nameof(conditions));
            }
        }

        if (filter.Count == 0)
        {
            // A required match-all keeps should clauses optional in a preference-only query.
            filter.Add(new MatchAllQuery());
        }

        var request = new SearchRequest(clothingIndex)
        {
            Query = new BoolQuery { Filter = filter, Should = should, MustNot = mustNot, MinimumShouldMatch = 0 },
            Size = ResultLimit,
            Sort =
            [
                new SortOptions { Score = new ScoreSort { Order = SortOrder.Desc } },
                new SortOptions { Field = new FieldSort { Field = ClothingFields.ProductId, Order = SortOrder.Asc } }
            ]
        };
        var (response, _) = await SearchAsync<ClothingProduct>(request, nameof(FindAsync), cancellationToken);
        var products = new List<ClothingProduct>(response.Hits.Count);
        foreach (var hit in response.Hits)
        {
            if (hit.Index != clothingIndex || hit.Source is not { } product
                || string.IsNullOrWhiteSpace(product.ProductId) || product.ProductId != hit.Id)
            {
                throw new HttpRequestException("Elasticsearch returned an invalid clothing product.");
            }

            products.Add(product);
        }

        return products;
    }

    public async Task<ClothingSearchPageDto> FindAdvancedAsync(ClothingSearchQuery query, CancellationToken cancellationToken)
    {
        if (!UsesAdvancedCatalog || query.Offset is < 0 or > MaximumResultWindow - ClothingSearchCriteria.PageSize)
        {
            throw new InvalidOperationException("The selected clothing catalog or page does not support advanced search.");
        }

        var request = AdvancedClothingQuery.Create(clothingIndex, query);
        var (response, revision) = await SearchAsync<ClothingProductFamily>(request, nameof(FindAdvancedAsync), cancellationToken,
            query.ExpectedCatalog);
        var total = ExactTotal(response.HitsMetadata.Total);
        if (response.Hits.Count != Math.Min(ClothingSearchCriteria.PageSize, Math.Max(total - query.Offset, 0)))
        {
            throw new HttpRequestException("Elasticsearch did not return a complete advanced clothing page.");
        }

        var products = new List<ClothingSearchProductDto>(response.Hits.Count);
        foreach (var hit in response.Hits)
        {
            if (hit.Index != clothingIndex || hit.Source is not { Variants: not null } family
                || string.IsNullOrEmpty(family.ProductId) || family.ProductId != hit.Id
                || hit.InnerHits?.TryGetValue(AdvancedClothingQuery.MatchedVariants, out var variants) != true
                || variants?.Hits is not { Hits.Count: > 0 } variantPage || variantPage.Hits.Count != ExactTotal(variantPage.Total))
            {
                throw new HttpRequestException("Elasticsearch did not return verified matching clothing variants.");
            }

            var matches = new List<ClothingSearchVariantDto>(variantPage.Hits.Count);
            foreach (var variantHit in variantPage.Hits)
            {
                if (variantHit.Index != clothingIndex || variantHit.Id != hit.Id
                    || variantHit.Nested is not { Field: AdvancedClothingQuery.VariantsPath, Offset: >= 0, Nested: null } nested
                    || nested.Offset >= family.Variants.Length || family.Variants[nested.Offset] is not { Sku.Length: > 0 } variant
                    || matches.Exists(existing => existing.Sku == variant.Sku))
                {
                    throw new HttpRequestException("Elasticsearch returned an invalid nested clothing hit.");
                }

                matches.Add(new ClothingSearchVariantDto(variant.Sku, variant.Color, variant.Size, variant.Price, variant.OriginalPrice,
                    variant.Currency, variant.StockQuantity, variant.Availability, variant.IsOnSale));
            }

            products.Add(new ClothingSearchProductDto(family.ProductId, family.ProductName, family.Brand, family.Rating,
                family.ReviewCount, matches.ToArray()));
        }

        return new ClothingSearchPageDto(query.Criteria, revision, products.ToArray(), total, query.Offset, ClothingSearchCriteria.PageSize);
    }

    public async Task<string?> GetBenchmarkFingerprintAsync(CancellationToken cancellationToken)
    {
        if (!enabled || clothingIndex != SeedGenerators.SeedGenerator.BenchmarkIndexName)
        {
            return null;
        }

        var mappings = await client.ReadWireAsync<Dictionary<string, CatalogMapping>>(
            $"/{clothingIndex}/_mapping?filter_path=*.mappings._meta.catalog_revision", cancellationToken);
        return mappings.Count == 1 && mappings.TryGetValue(clothingIndex, out var index) ? index.Mappings?.Meta?.CatalogRevision : null;
    }

    private async Task<(SearchResponse<TDocument> Response, ClothingCatalogRevisionDto Revision)> SearchAsync<TDocument>(SearchRequest request,
        string operation, CancellationToken cancellationToken, ClothingCatalogRevisionDto? expectedCatalog = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!enabled)
        {
            throw new HttpRequestException("Elasticsearch clothing search is disabled.");
        }

        request.AllowPartialSearchResults = false;
        var started = Stopwatch.GetTimestamp();
        try
        {
            var revision = await ReadRevisionAsync(cancellationToken);
            if (expectedCatalog is not null && revision != expectedCatalog)
            {
                throw new ClothingCatalogChangedException();
            }

            var response = await client.SearchAsync<TDocument>(request, cancellationToken);
            response.EnsureSuccess(cancellationToken);
            if (response.TimedOut)
            {
                throw new TimeoutException("Elasticsearch clothing search timed out.");
            }

            if (await ReadRevisionAsync(cancellationToken) != revision)
            {
                if (UsesAdvancedCatalog)
                {
                    throw new ClothingCatalogChangedException();
                }

                throw new HttpRequestException("The clothing catalog changed during the search.");
            }

            if (response.Shards is not { Total: > 0, Failed: 0 } shards || shards.Successful != shards.Total)
            {
                throw new HttpRequestException("Elasticsearch did not return a complete clothing search response.");
            }

            return (response, revision);
        }
        catch (UnsupportedProductException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            throw new HttpRequestException(ElasticsearchResponses.UnsupportedProductMessage);
        }
        finally
        {
            logger.LogInformation("Elasticsearch {Operation} ended after {DurationMs} ms.", operation, Stopwatch.GetElapsedTime(started).TotalMilliseconds);
        }

    }

    private static long ExactTotal(Union<TotalHits, long>? value)
    {
        var count = value?.Match(total => total is { Relation: TotalHitsRelation.Eq } ? total.Value : -1, total => total) ?? -1;
        return count >= 0 ? count : throw new HttpRequestException("Elasticsearch did not return an exact result count.");
    }

    private async Task<ClothingCatalogRevisionDto> ReadRevisionAsync(CancellationToken cancellationToken)
    {
        await client.VerifyInstanceAsync(clusterName, clusterUuid, cancellationToken);
        return await client.ReadIndexRevisionAsync(clothingIndex, cancellationToken);
    }

    private sealed record CatalogMapping(MappingMetadata? Mappings);
    private sealed record MappingMetadata([property: JsonPropertyName("_meta")] CatalogMetadata? Meta);
    private sealed record CatalogMetadata(string? CatalogRevision);
}
