namespace AICore.API.DependencyInjection;

internal static class LlmClientRegistration
{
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
                .ConfigurePrimaryHttpMessageHandler(provider => new HttpClientHandler
                {
                    AllowAutoRedirect = false,
                    UseCookies = false,
                    UseProxy = !provider.GetRequiredService<LLMClientFactory>().GetConnection(id).Endpoint.IsLoopback
                })
                .RemoveAllLoggers();
        }
    }

    public static void RegisterAuthentication(IServiceCollection services)
    {
        services.AddHttpClient<ChatGptAuthentication>(client => client.Timeout = ChatGptAuthentication.HttpTimeout)
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
            .RemoveAllLoggers();
    }
}
