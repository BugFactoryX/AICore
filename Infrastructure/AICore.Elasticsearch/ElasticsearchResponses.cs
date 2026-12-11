namespace AICore.Elasticsearch;

internal static class ElasticsearchResponses
{
    public const string UnsupportedProductMessage = "The configured search endpoint did not identify itself as Elasticsearch.";
    private static readonly JsonSerializerOptions WireOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        AllowDuplicateProperties = false
    };

    public static async Task VerifyInstanceAsync(this ElasticsearchClient client, string clusterName, string clusterUuid,
        CancellationToken cancellationToken)
    {
        var info = await client.InfoAsync(cancellationToken);
        info.EnsureSuccess(cancellationToken);
        if (info.ClusterName != clusterName || info.ClusterUuid != clusterUuid)
        {
            throw new HttpRequestException("The Elasticsearch instance does not match the configured AICore cluster identity.");
        }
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
}
