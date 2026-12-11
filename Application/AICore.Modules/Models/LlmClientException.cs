namespace AICore.Modules.Models;

public sealed class LlmClientException(ChatErrorCode code, HttpStatusCode? statusCode = null, ModelTokensDto? usage = null,
    string? modelId = null) : Exception(code.ToString())
{
    public ChatErrorCode Code { get; } = code;
    public HttpStatusCode? StatusCode { get; } = statusCode;
    public ModelTokensDto? Usage { get; } = usage;
    public string? ModelId { get; } = modelId;
}
