namespace AICore.API.DependencyInjection;

internal static class LlmClientRegistration
{
    private static readonly TimeSpan PooledConnectionLifetime = TimeSpan.FromMinutes(2);

    public static void Register(IServiceCollection services, IConfiguration settings)
    {
        RegisterAuthentication(services);
        services.AddTransient<LLMClientFactory>();

        foreach (var section in settings.GetRequiredSection(LlmConnectionOptions.SectionName).GetChildren())
        {
            var id = section[nameof(LlmConnectionOptions.Id)];
            if (string.IsNullOrWhiteSpace(id))
            {
                continue;
            }

            services.AddHttpClient(LLMClientFactory.GetHttpClientName(id), (provider, client) =>
                provider.GetRequiredService<LLMClientFactory>().ConfigureHttpClient(client, id))
                .ConfigurePrimaryHttpMessageHandler(provider => new SocketsHttpHandler
                {
                    AllowAutoRedirect = false,
                    UseCookies = false,
                    UseProxy = provider.GetRequiredService<LLMClientFactory>().GetConnection(id).Endpoint?.IsLoopback != true,
                    PooledConnectionLifetime = PooledConnectionLifetime
                })
                .SetHandlerLifetime(Timeout.InfiniteTimeSpan)
                .RemoveAllLoggers();
        }
    }

    public static void RegisterAuthentication(IServiceCollection services)
    {
        services.AddHttpClient(nameof(ChatGptAuthentication), client => client.Timeout = ChatGptAuthentication.HttpTimeout)
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
            {
                AllowAutoRedirect = false,
                UseCookies = false,
                PooledConnectionLifetime = PooledConnectionLifetime
            })
            .SetHandlerLifetime(Timeout.InfiniteTimeSpan)
            .RemoveAllLoggers()
            .AddTypedClient((client, provider) =>
                new ChatGptAuthentication(client, provider.GetRequiredService<LocalDataPaths>().ChatGptDirectory));
    }
}
