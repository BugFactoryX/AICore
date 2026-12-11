namespace AICore.Console.DependencyInjection;

internal static class ServiceRegistration
{
    private static readonly TimeSpan ConnectionCloseTimeout = TimeSpan.FromSeconds(5);

    public static ServiceProvider BuildServiceProvider() => BuildServiceProvider(AppSettings.Load(), AnsiConsole.Console);

    internal static ServiceProvider BuildServiceProvider(IConfiguration configuration, IAnsiConsole terminal)
    {
        var services = new ServiceCollection();
        services.AddOptions<LocalizationOptions>()
            .Bind(configuration.GetSection(LocalizationOptions.SectionName), options => options.ErrorOnUnknownConfiguration = true);
        services.AddOptions<ApiOptions>()
            .Bind(configuration.GetRequiredSection(ApiOptions.SectionName), options => options.ErrorOnUnknownConfiguration = true)
            .Validate(settings => settings.HasLoopbackHttpAddress(), "Api:BaseUrl must be an absolute loopback HTTP address.");
        services.AddOptions<LocalDataOptions>()
            .Bind(configuration.GetRequiredSection(LocalDataOptions.SectionName), options => options.ErrorOnUnknownConfiguration = true);
        services.AddSingleton<InteractiveSessionKey>();
        services.AddSingleton(terminal);

        services.AddHttpClient<ModulesApiClient>((provider, httpClient) =>
        {
            httpClient.BaseAddress = provider.GetRequiredService<IOptions<ApiOptions>>().Value.BaseUrl;
            httpClient.Timeout = TimeSpan.FromSeconds(5);
        }).ConfigurePrimaryHttpMessageHandler(() => new LoopbackTransportHandler()).RemoveAllLoggers();
        services.AddHttpClient<SessionApiClient>((provider, httpClient) =>
        {
            httpClient.BaseAddress = provider.GetRequiredService<IOptions<ApiOptions>>().Value.BaseUrl;
            httpClient.Timeout = TimeSpan.FromSeconds(5);
        }).ConfigurePrimaryHttpMessageHandler(provider => new LoopbackTransportHandler(provider.GetRequiredService<InteractiveSessionKey>()))
            .RemoveAllLoggers();
        services.AddSingleton(provider =>
        {
            var baseUrl = provider.GetRequiredService<IOptions<ApiOptions>>().Value.BaseUrl;
            var sessionKey = provider.GetRequiredService<InteractiveSessionKey>();
            return new HubConnectionBuilder().WithUrl(new Uri(baseUrl, ApiEndpoints.ChatHub), options =>
            {
                options.CloseTimeout = ConnectionCloseTimeout;
                options.Headers[ApiEndpoints.SessionScopeHeader] = InteractiveSessionKey.Scope;
                options.AccessTokenProvider = () => Task.FromResult<string?>(sessionKey.Value);
                options.HttpMessageHandlerFactory = handler =>
                {
                    handler.Dispose();
                    return new LoopbackTransportHandler();
                };
                options.WebSocketFactory = (context, cancellationToken) =>
                    LoopbackTransportHandler.ConnectWebSocketAsync(context, sessionKey.Value, cancellationToken);
            }).Build();
        });
        services.AddTransient<ChatHubClient>();
        services.AddTransient<ChatPage>();
        services.AddTransient<ChatSession>();
        services.AddTransient<MainMenu>();

        return services.BuildServiceProvider();
    }
}
