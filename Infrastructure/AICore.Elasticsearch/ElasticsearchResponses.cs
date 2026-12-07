namespace AICore.Elasticsearch;

internal static class ElasticsearchResponses
{
    public const string UnsupportedProductMessage = "The configured search endpoint did not identify itself as Elasticsearch.";

    public static void EnsureSuccess(this ElasticsearchResponse response, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (response.IsValidResponse)
        {
            return;
        }

        var details = response.ApiCallDetails;
        if (details?.OriginalException is OperationCanceledException or TimeoutException
            || details?.HttpStatusCode is (int)HttpStatusCode.RequestTimeout or (int)HttpStatusCode.GatewayTimeout)
        {
            throw new TimeoutException("Elasticsearch did not respond within the request timeout.");
        }

        HttpStatusCode? status = details?.HttpStatusCode is { } code ? (HttpStatusCode)code : null;
        throw new HttpRequestException("Elasticsearch request failed.", null, status);
    }
}
