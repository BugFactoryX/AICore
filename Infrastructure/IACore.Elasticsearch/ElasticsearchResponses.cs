namespace IACore.Elasticsearch;

internal static class ElasticsearchResponses
{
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
