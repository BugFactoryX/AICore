namespace IACore.LLMClients.Clients.OpenAI.Models;

internal sealed record OpenAiChatRequest(string Model, string Instructions, OpenAiInputMessage[] Input, bool Store, bool Stream,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull), JsonPropertyName("max_output_tokens")] int? MaxOutputTokens,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] double? Temperature);

internal sealed record OpenAiInputMessage(string Role, string Content);
