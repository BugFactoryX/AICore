namespace AICore.LLMClients.Clients;

public sealed class LLMClientFactory(IHttpClientFactory httpClients, IOptionsMonitor<List<LlmConnectionOptions>> connections,
    IServiceProvider services, ILogger<LLMClientFactory> logger)
{
    private const int MaxOllamaResponseBytes = 512 * 1024;

    public static string GetHttpClientName(string connectionId) => $"LlmConnection:{connectionId.ToUpperInvariant()}";

    public LlmConnectionOptions GetConnection(string connectionId) => connections.CurrentValue.Find(connection =>
        string.Equals(connection.Id, connectionId, StringComparison.OrdinalIgnoreCase))
        ?? throw new InvalidOperationException("The selected LLM connection is not configured.");

    public void ConfigureHttpClient(HttpClient client, string connectionId)
    {
        var connection = GetConnection(connectionId);
        var endpoint = connection.Endpoint ?? throw new InvalidOperationException("The selected LLM connection has no endpoint.");
        client.BaseAddress = endpoint.AbsoluteUri.EndsWith('/') ? endpoint : new Uri($"{endpoint.AbsoluteUri}/");
        if (LlmConnectionValidation.IsOpenAi(connection))
        {
            // The OpenAI client owns the deadline throughout the response stream.
            client.Timeout = Timeout.InfiniteTimeSpan;
        }
        else
        {
            client.Timeout = TimeSpan.FromSeconds(connection.TimeoutSeconds);
            client.MaxResponseContentBufferSize = MaxOllamaResponseBytes;
        }
    }

    public ILLMClient Resolve(string connectionId)
    {
        var connection = GetConnection(connectionId);
        var httpClient = httpClients.CreateClient(GetHttpClientName(connection.Id));
        try
        {
            ILLMClient client = connection switch
            {
                _ when LlmConnectionValidation.IsOpenAi(connection) => ActivatorUtilities.CreateInstance<OpenAiClient>(services, httpClient, connection),
                _ when LlmConnectionValidation.IsOllama(connection) => ActivatorUtilities.CreateInstance<OllamaClient>(services, httpClient, connection),
                _ => throw new InvalidOperationException("The selected LLM provider is not supported.")
            };
            logger.LogInformation("Resolved LLM connection {ConnectionId} for {Provider} model {ModelId}.",
                connection.Id, connection.Provider, connection.ModelId);
            return client;
        }
        catch
        {
            httpClient.Dispose();
            throw;
        }
    }
}
