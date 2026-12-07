namespace AICore.API.DependencyInjection;

internal static class LlmClientRegistration
{
    private static readonly TimeSpan ChatGptHttpTimeout = TimeSpan.FromSeconds(30);

    public static void Register(IServiceCollection services)
    {
        RegisterAuthentication(services);
        services.AddHttpClient(nameof(ILLMClient), (provider, client) =>
        {
            var connection = provider.GetRequiredService<LlmConnectionOptions>();
            var endpoint = connection.Endpoint;
            client.BaseAddress = endpoint.AbsoluteUri.EndsWith('/') ? endpoint : new Uri($"{endpoint.AbsoluteUri}/");
            // The OpenAI adapter owns a deadline that also covers reading the response stream.
            client.Timeout = LlmConnectionValidation.IsOpenAi(connection)
                ? Timeout.InfiniteTimeSpan
                : TimeSpan.FromSeconds(connection.TimeoutSeconds
                    ?? throw new InvalidOperationException("The active LLM connection requires a timeout."));
        })
            .ConfigurePrimaryHttpMessageHandler(provider => new HttpClientHandler
            {
                AllowAutoRedirect = false,
                UseCookies = false,
                UseProxy = !provider.GetRequiredService<LlmConnectionOptions>().Endpoint.IsLoopback
            })
            .RemoveAllLoggers()
            .AddTypedClient<OllamaClient>()
            .AddTypedClient<OpenAiClient>();
        services.AddTransient<ILLMClient>(provider =>
            LlmConnectionValidation.IsOpenAi(provider.GetRequiredService<LlmConnectionOptions>())
                ? provider.GetRequiredService<OpenAiClient>()
                : provider.GetRequiredService<OllamaClient>());
    }

    public static void RegisterAuthentication(IServiceCollection services)
    {
        services.AddHttpClient<ChatGptAuthentication>(client => client.Timeout = ChatGptHttpTimeout)
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
            .RemoveAllLoggers();
    }
}
