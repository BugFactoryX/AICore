using IACore.LLMClients.Clients.Ollama.Models;

namespace IACore.LLMClients.Clients.Ollama.Mappers;

internal static class OllamaMapper
{
    public static OllamaChatRequest ToModel(this LlmRequestDto request, LlmConnectionConfiguration configuration)
    {
        OllamaChatMessage[] messages =
        [
            new("system", request.SystemPrompt),
            new("user", request.UserPrompt)
        ];

        return new OllamaChatRequest(configuration.ModelId, messages, Stream: false, Think: false,
            Options: new OllamaChatOptions(configuration.Temperature, configuration.MaxTokens));
    }

    public static LlmResponseDto? ToDto(this OllamaChatResponse? response)
    {
        return response?.Message?.Content is { } content ? new LlmResponseDto(content) : null;
    }
}
