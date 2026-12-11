namespace AICore.Elasticsearch.ClothingSearch;

public sealed class ClothingProductSearch(ElasticsearchClient client, string clothingIndex, string clusterName,
    string clusterUuid, bool enabled, ILogger<ClothingProductSearch> logger) : IClothingProductSearch
{
    private const int ResultLimit = 20;
    private const int FacetLimit = 128;
    private const string RevisionFields = "_shards,indices.*.uuid,indices.*.shards.*.routing.primary,indices.*.shards.*.seq_no";

    public async Task<ClothingCatalogRevisionDto?> GetRevisionAsync(CancellationToken cancellationToken) =>
        enabled ? await ReadRevisionAsync(cancellationToken) : null;

    public async Task<IReadOnlyList<ClothingFacet>> GetFacetsAsync(CancellationToken cancellationToken)
    {
        // The SDK represents named aggregations as a dictionary in the request protocol.
        var aggregations = ClothingFields.Filterable.ToDictionary(field => field,
            field => (Aggregation)new TermsAggregation { Field = field, Size = FacetLimit }, StringComparer.Ordinal);
        var response = await SearchAsync(new SearchRequest(clothingIndex) { Size = 0, Aggregations = aggregations }, nameof(GetFacetsAsync), cancellationToken);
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
        var response = await SearchAsync(request, nameof(FindAsync), cancellationToken);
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

    private async Task<SearchResponse<ClothingProduct>> SearchAsync(SearchRequest request, string operation, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!enabled)
        {
            throw new HttpRequestException("Elasticsearch clothing search is disabled.");
        }

        request.AllowPartialSearchResults = false;
        var started = Stopwatch.GetTimestamp();
        SearchResponse<ClothingProduct> response;
        try
        {
            var revision = await ReadRevisionAsync(cancellationToken);
            response = await client.SearchAsync<ClothingProduct>(request, cancellationToken);
            response.EnsureSuccess(cancellationToken);
            if (response.TimedOut)
            {
                throw new TimeoutException("Elasticsearch clothing search timed out.");
            }

            if (await ReadRevisionAsync(cancellationToken) != revision)
            {
                throw new HttpRequestException("The clothing catalog changed during the search.");
            }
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

        return response;
    }

    private async Task<ClothingCatalogRevisionDto> ReadRevisionAsync(CancellationToken cancellationToken)
    {
        await client.VerifyInstanceAsync(clusterName, clusterUuid, cancellationToken);
        var result = await client.ReadWireAsync<CatalogStats>(
            $"/{clothingIndex}/_stats/docs?level=shards&filter_path={RevisionFields}", cancellationToken);
        if (result.Shards is not { Total: > 0, Failed: 0 } shards || shards.Successful != shards.Total
            || result.Indices is not { Count: 1 } indices || !indices.TryGetValue(clothingIndex, out var index)
            || index.Uuid is not { Length: > 0 } uuid || index.Shards is not { Count: 1 } primaryShard)
        {
            throw new HttpRequestException("Elasticsearch did not confirm the concrete AICore clothing index.");
        }

        var primary = primaryShard.Values.Single().Where(shard => shard.Routing?.Primary == true).Take(2).ToArray();
        if (primary is not [{ SeqNo: { MaxSeqNo: >= -1 } sequence }] || sequence.GlobalCheckpoint != sequence.MaxSeqNo)
        {
            throw new HttpRequestException("Elasticsearch did not return a stable clothing catalog revision.");
        }

        return new ClothingCatalogRevisionDto(uuid, sequence.MaxSeqNo.Value);
    }

    private sealed record CatalogStats([property: JsonPropertyName("_shards")] RevisionShards? Shards,
        Dictionary<string, CatalogIndex>? Indices);
    private sealed record RevisionShards(int? Total, int? Successful, int? Failed);
    private sealed record CatalogIndex(string? Uuid, Dictionary<string, CatalogShard[]>? Shards);
    private sealed record CatalogShard(ShardRouting? Routing, ShardSequence? SeqNo);
    private sealed record ShardRouting(bool? Primary);
    private sealed record ShardSequence(long? MaxSeqNo, long? GlobalCheckpoint);
}
