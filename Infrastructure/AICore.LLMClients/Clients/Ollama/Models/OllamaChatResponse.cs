namespace AICore.LLMClients.Clients.Ollama.Models;

internal sealed record OllamaChatResponse(OllamaChatMessage? Message, bool? Done, string? Model,
    [property: JsonPropertyName("prompt_eval_count")] int? InputTokens,
    [property: JsonPropertyName("eval_count")] int? OutputTokens,
    [property: JsonPropertyName("prompt_eval_cached_count")] int? CachedInputTokens);

internal sealed record OllamaChatMessage(string? Role = null, string? Content = null);
