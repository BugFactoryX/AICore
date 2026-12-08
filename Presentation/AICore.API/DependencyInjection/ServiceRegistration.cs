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
        var activeModules = ChatConfiguration.Register(services, backend, builder.Configuration);
        LlmClientRegistration.Register(services, backend);
        ElasticsearchRegistration.Register(services, settings, importCatalog: false);
        RegisterChatModules(services, activeModules);

        services.AddSingleton(provider =>
        {
            var factory = provider.GetRequiredService<LLMClientFactory>();
            return activeModules.Select(active =>
            {
                var connection = factory.GetConnection(active.ConnectionId);
                return new ActiveModuleDto(active.Id, connection.Provider, connection.ModelId);
            }).ToArray();
        });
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
                services.AddSingleton(ChatConfiguration.Register(services, backend, builder.Configuration));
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

    private static void RegisterChatModules(IServiceCollection services, IReadOnlyList<ActiveModuleOptions> activeModules)
    {
        foreach (var active in activeModules)
        {
            services.AddKeyedSingleton<ILLMClient>(active.Id.ToUpperInvariant(), (provider, _) =>
                provider.GetRequiredService<LLMClientFactory>().Resolve(active.ConnectionId));
        }

        if (activeModules.Any(active => string.Equals(active.Id, ClothingSearchModule.ModuleId, StringComparison.OrdinalIgnoreCase)))
        {
            services.AddSingleton<ClothingSearchPlugin>();
            services.AddKeyedSingleton<IChatModule>(ClothingSearchModule.ModuleId.ToUpperInvariant(), (provider, key) =>
            {
                var culture = provider.GetRequiredService<IOptions<LocalizationOptions>>().Value.GetCulture();
                var llmClient = provider.GetRequiredKeyedService<ILLMClient>(key);
                var extraction = new ClothingExtraction(llmClient, provider.GetRequiredService<ILogger<ClothingExtraction>>());
                return ActivatorUtilities.CreateInstance<ClothingSearchModule>(provider, extraction,
                    Messages.GetForCulture(LocalizationKeys.ClothingSearchHelp, culture),
                    Messages.GetForCulture(LocalizationKeys.ClothingSearchClarifyIntent, culture),
                    Messages.GetForCulture(LocalizationKeys.ClothingSearchNoProducts, culture),
                    Messages.GetForCulture(LocalizationKeys.ClothingSearchResults, culture));
            });
        }

        services.AddSingleton<IReadOnlyList<IChatModule>>(provider =>
        {
            var modules = new List<IChatModule>(activeModules.Count);
            foreach (var active in activeModules)
            {
                var module = provider.GetKeyedService<IChatModule>(active.Id.ToUpperInvariant());
                if (module is null || !string.Equals(module.Id, active.Id, StringComparison.OrdinalIgnoreCase))
                {
                    throw new ActiveModulesConfigurationException(LocalizationKeys.ActiveModulesNotRegistered);
                }

                modules.Add(module);
            }

            return modules.AsReadOnly();
        });
        services.AddSingleton<PromptOrchestrator>();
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
