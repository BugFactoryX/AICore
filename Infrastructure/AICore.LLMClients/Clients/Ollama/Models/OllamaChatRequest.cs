namespace AICore.LLMClients.Clients.Ollama.Models;

internal sealed record OllamaChatRequest(string Model, OllamaChatMessage[] Messages, bool Stream, bool Think,
    OllamaChatOptions Options);

internal sealed record OllamaChatOptions(double? Temperature,
    [property: JsonPropertyName("num_predict")] int? NumPredict,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull), JsonPropertyName("num_ctx")] int? NumContext);
