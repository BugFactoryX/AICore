namespace AICore.Console.DependencyInjection;

internal static class ServiceRegistration
{
    private static readonly TimeSpan ConnectionCloseTimeout = TimeSpan.FromSeconds(5);

    public static ServiceProvider BuildServiceProvider()
    {
        var configuration = AppSettings.Load();
        var services = new ServiceCollection();
        services.AddOptions<LocalizationOptions>()
            .Bind(configuration.GetSection(LocalizationOptions.SectionName), options => options.ErrorOnUnknownConfiguration = true);
        services.AddOptions<ApiOptions>()
            .Bind(configuration.GetRequiredSection(ApiOptions.SectionName), options => options.ErrorOnUnknownConfiguration = true)
            .Validate(settings => settings.HasLoopbackHttpAddress(), "Api:BaseUrl must be an absolute loopback HTTP address.");

        services.AddHttpClient<ModulesApiClient>((provider, httpClient) =>
        {
            httpClient.BaseAddress = provider.GetRequiredService<IOptions<ApiOptions>>().Value.BaseUrl;
            httpClient.Timeout = TimeSpan.FromSeconds(5);
        }).ConfigurePrimaryHttpMessageHandler(() => new LoopbackTransportHandler()).RemoveAllLoggers();
        services.AddSingleton(provider =>
        {
            var baseUrl = provider.GetRequiredService<IOptions<ApiOptions>>().Value.BaseUrl;
            return new HubConnectionBuilder().WithUrl(new Uri(baseUrl, ApiEndpoints.ChatHub), options =>
            {
                options.CloseTimeout = ConnectionCloseTimeout;
                options.HttpMessageHandlerFactory = handler =>
                {
                    handler.Dispose();
                    return new LoopbackTransportHandler();
                };
                options.WebSocketFactory = LoopbackTransportHandler.ConnectWebSocketAsync;
            }).Build();
        });
        services.AddTransient<ChatHubClient>();
        services.AddTransient<ChatPage>();
        services.AddTransient<MainMenu>();

        return services.BuildServiceProvider();
    }
}
