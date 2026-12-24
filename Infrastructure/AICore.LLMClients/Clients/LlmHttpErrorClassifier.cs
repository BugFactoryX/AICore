namespace AICore.LLMClients.Clients;

internal static class LlmHttpErrorClassifier
{
    public static ChatErrorCode Classify(HttpStatusCode? status) => status switch
    {
        HttpStatusCode.Unauthorized => ChatErrorCode.AuthenticationRequired,
        HttpStatusCode.Forbidden => ChatErrorCode.PermissionDenied,
        HttpStatusCode.NotFound => ChatErrorCode.ModelNotFound,
        HttpStatusCode.TooManyRequests => ChatErrorCode.RateLimit,
        HttpStatusCode.RequestTimeout or HttpStatusCode.GatewayTimeout => ChatErrorCode.ProviderTimeout,
        >= HttpStatusCode.InternalServerError => ChatErrorCode.ProviderUnavailable,
        null => ChatErrorCode.NetworkError,
        _ => ChatErrorCode.InvalidProviderResponse
    };
}
