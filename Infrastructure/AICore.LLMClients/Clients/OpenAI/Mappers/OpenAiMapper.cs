namespace AICore.LLMClients.Clients.OpenAI.Mappers;

internal static class OpenAiMapper
{
    public static OpenAiChatRequest ToOpenAiRequest(this LlmRequestDto request, LlmConnectionOptions configuration) =>
        new(configuration.ModelId, request.SystemPrompt, [new OpenAiInputMessage("user", request.UserPrompt)], Store: false, Stream: true,
            MaxOutputTokens: configuration.UseChatGPT ? null : configuration.MaxTokens,
            Temperature: configuration.UseChatGPT ? null : configuration.Temperature);

    public static ChatGptModelDto ToDto(this ChatGptModel model) =>
        new(model.Slug, string.IsNullOrWhiteSpace(model.DisplayName) ? model.Slug : model.DisplayName);
}
