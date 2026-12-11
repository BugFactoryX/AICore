namespace AICore.Modules.Models;

public sealed class LlmClientException(ChatErrorCode code, HttpStatusCode? statusCode = null) : Exception(code.ToString())
{
    public ChatErrorCode Code { get; } = code;
    public HttpStatusCode? StatusCode { get; } = statusCode;
}
