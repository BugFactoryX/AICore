namespace AICore.API.DependencyInjection;

internal static class ServiceRegistration
{
    public static void Register(WebApplicationBuilder builder, IConfiguration settings, IConfiguration backend)
    {
        var services = builder.Services;
        RegisterListener(builder, settings);
        services.AddOptions<LocalizationOptions>()
            .Bind(settings.GetSection(LocalizationOptions.SectionName), options => options.ErrorOnUnknownConfiguration = true)
            .ValidateOnStart();
        ChatConfiguration.Register(services, backend, builder.Configuration, requireRegisteredModule: true);
        LlmClientRegistration.Register(services, backend);
        ElasticsearchRegistration.Register(services, settings, importCatalog: false);

        services.AddTransient<ILLMClient>(provider => provider.GetRequiredService<LLMClientFactory>()
            .Resolve(provider.GetRequiredService<ActiveModuleOptions>().ConnectionId));
        services.AddTransient<ClothingExtraction>();
        services.AddTransient<ClothingSearchFeature>();
        services.AddTransient<ClothingSearchPlugin>();
        services.AddKeyedTransient<IChatModule>(ClothingSearchModule.ModuleId.ToUpperInvariant(), (provider, _) =>
        {
            var culture = provider.GetRequiredService<IOptions<LocalizationOptions>>().Value.GetCulture();
            return ActivatorUtilities.CreateInstance<ClothingSearchModule>(provider,
                Messages.GetForCulture(LocalizationKeys.ClothingSearchClarifyIntent, culture),
                Messages.GetForCulture(LocalizationKeys.ClothingSearchNoProducts, culture),
                Messages.GetForCulture(LocalizationKeys.ClothingSearchResults, culture));
        });
        services.AddTransient(provider => new PromptOrchestrator(provider.GetRequiredService<ChatFeature>(),
            provider.GetRequiredService<ActiveModuleOptions>(), moduleId => provider.GetRequiredKeyedService<IChatModule>(moduleId.ToUpperInvariant()),
            provider.GetRequiredService<ILogger<PromptOrchestrator>>()));
        services.AddSingleton(provider =>
        {
            var active = provider.GetRequiredService<ActiveModuleOptions>();
            var connection = provider.GetRequiredService<LLMClientFactory>().GetConnection(active.ConnectionId);
            return new ActiveModuleDto(active.Id, connection.Provider, connection.ModelId);
        });
        services.AddTransient<ChatFeature>();
        services.AddControllers();
        services.AddSignalR(options => options.EnableDetailedErrors = false);
        services.AddOpenApi();
    }

    public static void RegisterCommand(HostApplicationBuilder builder, ApiCommandKind kind, IConfiguration? settings, IConfiguration? backend)
    {
        var services = builder.Services;
        switch (kind)
        {
            case ApiCommandKind.ImportCatalog when settings is not null:
                ElasticsearchRegistration.Register(services, settings, importCatalog: true);
                break;
            case ApiCommandKind.ChatGptModels when backend is not null:
                ChatConfiguration.Register(services, backend, builder.Configuration, requireRegisteredModule: false);
                LlmClientRegistration.Register(services, backend);
                break;
            case ApiCommandKind.ChatGptLogin or ApiCommandKind.ChatGptConsent or ApiCommandKind.ChatGptDifferentAccount
                or ApiCommandKind.ChatGptLogout:
                LlmClientRegistration.RegisterAuthentication(services);
                break;
            default:
                throw new InvalidOperationException("The selected command configuration is missing.");
        }
    }

    private static void RegisterListener(WebApplicationBuilder builder, IConfiguration settings)
    {
        builder.WebHost.PreferHostingUrls(false);
        var services = builder.Services;
        services.AddOptions<ApiOptions>()
            .Bind(settings.GetRequiredSection(ApiOptions.SectionName), options => options.ErrorOnUnknownConfiguration = true)
            .Validate(options => options.HasLoopbackHttpAddress(), "Api:BaseUrl must be an absolute loopback HTTP address.")
            .ValidateOnStart();
        services.AddOptions<KestrelServerOptions>().Configure<IOptions<ApiOptions>>((server, options) =>
        {
            var address = options.Value.BaseUrl;
            server.Configure(new ConfigurationBuilder().Build(), reloadOnChange: false);
            if (address.IdnHost == "localhost")
            {
                server.ListenLocalhost(address.Port);
            }
            else
            {
                server.Listen(IPAddress.Parse(address.IdnHost), address.Port);
            }
        });
        services.AddOptions<HostFilteringOptions>().Configure<IOptions<ApiOptions>>((hosts, options) =>
        {
            hosts.AllowedHosts = [options.Value.BaseUrl.Host];
            hosts.AllowEmptyHosts = false;
        });
    }
}
