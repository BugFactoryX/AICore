namespace AICore.Elasticsearch;

internal static class ElasticsearchResponses
{
    public const string UnsupportedProductMessage = "The configured search endpoint did not identify itself as Elasticsearch.";
    private const string RevisionFields = "_shards,indices.*.uuid,indices.*.shards.*.routing.primary,indices.*.shards.*.seq_no";
    private static readonly JsonSerializerOptions WireOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        AllowDuplicateProperties = false
    };

    public static async Task<(string Name, string Uuid)> VerifyInstanceAsync(this ElasticsearchClient client, string? clusterName, string? clusterUuid,
        CancellationToken cancellationToken)
    {
        var info = await client.InfoAsync(cancellationToken);
        info.EnsureSuccess(cancellationToken);
        if (string.IsNullOrWhiteSpace(info.ClusterName) || string.IsNullOrWhiteSpace(info.ClusterUuid) || info.ClusterUuid == "_na_"
            || (clusterName is not null && info.ClusterName != clusterName) || (clusterUuid is not null && info.ClusterUuid != clusterUuid))
        {
            throw new HttpRequestException("The Elasticsearch instance does not match the configured AICore cluster identity.");
        }

        return (info.ClusterName, info.ClusterUuid);
    }

    public static async Task<TResponse> ReadWireAsync<TResponse>(this ElasticsearchClient client, string path,
        CancellationToken cancellationToken) where TResponse : class
    {
        var response = await client.Transport.RequestAsync<StringResponse>(
            new EndpointPath(Elastic.Transport.HttpMethod.GET, path), cancellationToken: cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        if (response.ApiCallDetails?.HasSuccessfulStatusCode != true)
        {
            throw GetFailure(response.ApiCallDetails);
        }

        try
        {
            return JsonSerializer.Deserialize<TResponse>(response.Body, WireOptions)
                ?? throw new HttpRequestException("Elasticsearch returned an empty response.");
        }
        catch (JsonException)
        {
            throw new HttpRequestException("Elasticsearch returned invalid catalog metadata.");
        }
    }

    public static async Task<ClothingCatalogRevisionDto> ReadIndexRevisionAsync(this ElasticsearchClient client, string indexName,
        CancellationToken cancellationToken)
    {
        var result = await client.ReadWireAsync<CatalogStats>(
            $"/{indexName}/_stats/docs?level=shards&filter_path={RevisionFields}", cancellationToken);
        if (result.Shards is not { Total: > 0, Failed: 0 } shards || shards.Successful != shards.Total
            || result.Indices is not { Count: 1 } indices || !indices.TryGetValue(indexName, out var index)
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

    public static void EnsureSuccess(this ElasticsearchResponse response, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (response.IsValidResponse)
        {
            return;
        }

        throw GetFailure(response.ApiCallDetails);
    }

    private static Exception GetFailure(ApiCallDetails? details)
    {
        if (details?.OriginalException is OperationCanceledException or TimeoutException
            || details?.HttpStatusCode is (int)HttpStatusCode.RequestTimeout or (int)HttpStatusCode.GatewayTimeout)
        {
            return new TimeoutException("Elasticsearch did not respond within the request timeout.");
        }

        HttpStatusCode? status = details?.HttpStatusCode is { } code ? (HttpStatusCode)code : null;
        return new HttpRequestException("Elasticsearch request failed.", null, status);
    }

    private sealed record CatalogStats([property: JsonPropertyName("_shards")] RevisionShards? Shards,
        Dictionary<string, CatalogIndex>? Indices);
    private sealed record RevisionShards(int? Total, int? Successful, int? Failed);
    private sealed record CatalogIndex(string? Uuid, Dictionary<string, CatalogShard[]>? Shards);
    private sealed record CatalogShard(ShardRouting? Routing, ShardSequence? SeqNo);
    private sealed record ShardRouting(bool? Primary);
    private sealed record ShardSequence(long? MaxSeqNo, long? GlobalCheckpoint);
}
