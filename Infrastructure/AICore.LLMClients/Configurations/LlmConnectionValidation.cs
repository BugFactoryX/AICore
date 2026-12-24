namespace AICore.LLMClients.Configurations;

public static class LlmConnectionValidation
{
    public const string OpenAiProvider = "OpenAI";
    private const string OllamaProvider = "Ollama";
    private static readonly Uri DefaultOllamaEndpoint = new("http://localhost:11434");
    private static readonly Uri DefaultOpenAiEndpoint = new(ChatGptOAuthProtocol.Resource + "/");

    public static void ApplyDefaults(LlmConnectionOptions connection)
    {
        connection.Endpoint ??= IsOllama(connection) ? DefaultOllamaEndpoint : DefaultOpenAiEndpoint;
    }

    public static bool IsOpenAi(LlmConnectionOptions connection) =>
        string.Equals(connection.Provider, OpenAiProvider, StringComparison.OrdinalIgnoreCase);

    public static bool IsOllama(LlmConnectionOptions connection) =>
        string.Equals(connection.Provider, OllamaProvider, StringComparison.OrdinalIgnoreCase);

    public static string? FindError(IReadOnlyList<LlmConnectionOptions> connections)
    {
        // Connection lists are not bounded. Detect duplicate IDs in one pass.
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var connection in connections)
        {
            if (string.IsNullOrWhiteSpace(connection.Id) || !ids.Add(connection.Id))
            {
                return "llm-connections.json requires unique, non-empty connection IDs.";
            }

            var isOpenAi = IsOpenAi(connection);
            var isOllama = IsOllama(connection);
            if (!isOpenAi && !isOllama)
            {
                return "LLM connections must use the Ollama or OpenAI provider.";
            }

            if (string.IsNullOrWhiteSpace(connection.ModelId))
            {
                return "llm-connections.json requires a ModelId for each connection.";
            }

            if (connection.Endpoint is not
                { IsAbsoluteUri: true, Scheme: "http" or "https", UserInfo: "", Query: "", Fragment: "" })
            {
                return "llm-connections.json requires absolute HTTP(S) endpoints without credentials, queries or fragments.";
            }

            if (connection.TimeoutSeconds is <= 0 or > int.MaxValue / 1000)
            {
                return "TimeoutSeconds must be positive and within the HTTP client limit.";
            }

            if (connection.ApiKey.Length > 0)
            {
                if (connection.UseChatGPT)
                {
                    return "ApiKey and UseChatGPT are mutually exclusive.";
                }

                if (connection.ApiKey.Any(character => !char.IsAscii(character) || char.IsControl(character) || char.IsWhiteSpace(character)))
                {
                    return "The configured LLM API key contains invalid characters.";
                }

                if (connection.Endpoint.Scheme != Uri.UriSchemeHttps && !connection.Endpoint.IsLoopback)
                {
                    return "LLM API keys require HTTPS for non-loopback endpoints.";
                }
            }

            if (connection.UseChatGPT && (!isOpenAi || !OpenAiClient.IsPlanEndpoint(connection.Endpoint)))
            {
                return "UseChatGPT requires the official OpenAI Responses endpoint.";
            }

            if (connection.UseChatGPT && (connection.Temperature is not null || connection.MaxTokens is not null))
            {
                return "The ChatGPT plan does not support Temperature or MaxTokens.";
            }

            if ((connection.Temperature is double temperature && (!double.IsFinite(temperature) || temperature < 0))
                || connection.MaxTokens is <= 0)
            {
                return "Temperature must be finite and non-negative, and MaxTokens must be positive.";
            }

            if (isOllama && (connection.Temperature is null || connection.MaxTokens is null))
            {
                return "An Ollama connection requires finite, non-negative Temperature and positive MaxTokens.";
            }
        }

        return null;
    }
}
