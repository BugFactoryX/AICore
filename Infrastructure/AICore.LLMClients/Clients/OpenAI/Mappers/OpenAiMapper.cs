namespace AICore.LLMClients.Clients.OpenAI.Mappers;

internal static class OpenAiMapper
{
    public static OpenAiChatRequest ToOpenAiRequest(this LlmRequestDto request, LlmConnectionOptions configuration) =>
        new(configuration.ModelId, request.SystemPrompt,
            [.. request.History.Select(message => new OpenAiInputMessage(message.Role == HistoryEntryRole.User ? LlmWireValues.UserRole : LlmWireValues.AssistantRole,
                message.Text)), new OpenAiInputMessage(LlmWireValues.UserRole, request.UserPrompt)],
            Store: false, Stream: true, MaxOutputTokens: configuration.UseChatGPT ? null : request.MaxOutputTokens ?? configuration.MaxTokens,
            Temperature: configuration.UseChatGPT ? null : configuration.Temperature,
            ServiceTier: !configuration.UseChatGPT && request.ContextWindowTokens.HasValue ? "default" : null);

    public static ModelTokensDto? ToDto(this OpenAiUsage? usage) => usage is null ? null :
        new(usage.Input, usage.Output, usage.Total, usage.InputDetails?.Cached, usage.OutputDetails?.Reasoning,
            usage.InputDetails?.CacheWrite);

    public static ChatGptModelDto ToDto(this ChatGptModel model) =>
        new(model.Slug, string.IsNullOrWhiteSpace(model.DisplayName) ? model.Slug : model.DisplayName);
}
