namespace AICore.LLMClients.Clients.Ollama.Mappers;

internal static class OllamaMapper
{
    public static OllamaChatRequest ToModel(this LlmRequestDto request, LlmConnectionOptions configuration)
    {
        OllamaChatMessage[] messages =
        [
            new("system", request.SystemPrompt),
            .. request.History.Select(message => new OllamaChatMessage(message.Role == HistoryEntryRole.User ? LlmWireValues.UserRole : LlmWireValues.AssistantRole, message.Text)),
            new(LlmWireValues.UserRole, request.UserPrompt)
        ];

        return new OllamaChatRequest(configuration.ModelId, messages, Stream: false, Think: false,
            Options: new OllamaChatOptions(configuration.Temperature, request.MaxOutputTokens ?? configuration.MaxTokens, request.ContextWindowTokens));
    }

    public static LlmResponseDto ToDto(this OllamaChatResponse response)
    {
        long? total = response.InputTokens.HasValue && response.OutputTokens.HasValue
            ? (long)response.InputTokens.Value + response.OutputTokens.Value : null;
        var usage = new ModelTokensDto(response.InputTokens, response.OutputTokens, total, response.CachedInputTokens);
        return new LlmResponseDto(response.Message?.Content ?? string.Empty)
        {
            ModelId = response.Model,
            Usage = usage == new ModelTokensDto() ? null : usage
        };
    }
}
