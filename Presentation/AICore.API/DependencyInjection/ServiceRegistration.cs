namespace AICore.API.DependencyInjection;

internal static class ServiceRegistration
{
    public static void Register(WebApplicationBuilder builder, IConfiguration settings, IConfiguration backend, ApiCommand command)
    {
        var services = builder.Services;
        RegisterListener(builder, settings);
        services.AddOptions<LocalizationOptions>()
            .Bind(settings.GetSection(LocalizationOptions.SectionName), options => options.ErrorOnUnknownConfiguration = true)
            .ValidateOnStart();
        RegisterLocalData(services, settings, initializeDefault: true);
        services.AddSessions(settings);
        if (command.Benchmark)
        {
            services.PostConfigure<SessionsOptions>(options =>
            {
                options.Scope = SessionDataScope.Benchmark;
                options.Enabled |= command.Catalog == CatalogSeedProfile.Benchmark;
            });
        }

        SessionAccessRegistration.Register(services);
        var activeModules = ChatConfiguration.Register(services, backend);
        LlmClientRegistration.Register(services, backend);
        ElasticsearchRegistration.Register(services, settings, command.Catalog);
        RegisterChatModules(services, activeModules);

        services.AddControllers();
        services.AddSignalR(options => options.EnableDetailedErrors = false);
        services.AddOpenApi();
    }

    public static void RegisterCommand(HostApplicationBuilder builder, ApiCommandKind kind, IConfiguration? settings, IConfiguration? backend)
    {
        var services = builder.Services;
        switch (kind)
        {
            case ApiCommandKind.ChatGptModels when settings is not null && backend is not null:
                RegisterLocalData(services, settings, initializeDefault: false);
                services.AddSingleton(ChatConfiguration.Register(services, backend));
                LlmClientRegistration.Register(services, backend);
                break;
            case ApiCommandKind.ChatGptLogin or ApiCommandKind.ChatGptConsent or ApiCommandKind.ChatGptDifferentAccount
                or ApiCommandKind.ChatGptLogout when settings is not null:
                RegisterLocalData(services, settings, initializeDefault: kind != ApiCommandKind.ChatGptLogout);
                LlmClientRegistration.RegisterAuthentication(services);
                break;
            default:
                throw new InvalidOperationException("The selected command configuration is missing.");
        }
    }

    private static void RegisterLocalData(IServiceCollection services, IConfiguration settings, bool initializeDefault)
    {
        services.AddOptions<LocalDataOptions>()
            .Bind(settings.GetSection(LocalDataOptions.SectionName), options => options.ErrorOnUnknownConfiguration = true)
            .ValidateOnStart();
        services.AddSingleton(provider => new LocalDataPaths(provider.GetRequiredService<IOptions<LocalDataOptions>>().Value, initializeDefault));
    }

    private static void RegisterChatModules(IServiceCollection services, IReadOnlyList<ActiveModuleOptions> activeModules)
    {
        foreach (var active in activeModules)
        {
            services.AddKeyedSingleton<ILLMClient>(active.Id.ToUpperInvariant(), (provider, _) =>
                provider.GetRequiredService<LLMClientFactory>().Resolve(active.ConnectionId));
        }

        var clothing = activeModules.FirstOrDefault(active => string.Equals(active.Id, ClothingSearchModule.ModuleId, StringComparison.OrdinalIgnoreCase));
        if (clothing is not null)
        {
            services.AddSingleton<ClothingSearchPlugin>();
            services.AddKeyedSingleton<IChatModule>(ClothingSearchModule.ModuleId.ToUpperInvariant(), (provider, key) =>
            {
                var culture = provider.GetRequiredService<IOptions<LocalizationOptions>>().Value.GetCulture();
                var llmClient = provider.GetRequiredKeyedService<ILLMClient>(key);
                var extraction = new ClothingExtraction(llmClient, provider.GetRequiredService<LlmCallExecutor>(),
                    provider.GetRequiredService<ILogger<ClothingExtraction>>());
                var connection = provider.GetRequiredService<LLMClientFactory>().GetConnection(clothing.ConnectionId);
                var runtime = new ChatRuntimeRevisionDto(clothing.Id, connection.Id, connection.Provider, connection.ModelId,
                    connection.UseChatGPT, connection.Temperature, connection.MaxTokens, connection.TimeoutSeconds);
                runtime = AddBenchmarkPolicy(provider, runtime, connection);
                var labels = new ClothingSearchLabels(
                    Messages.GetForCulture(LocalizationKeys.ClothingSearchSummary, culture),
                    Messages.GetForCulture(LocalizationKeys.ClothingSearchRating, culture),
                    Messages.GetForCulture(LocalizationKeys.ClothingSearchInStock, culture),
                    Messages.GetForCulture(LocalizationKeys.ClothingSearchOutOfStock, culture),
                    Messages.GetForCulture(LocalizationKeys.ClothingSearchSale, culture),
                    Messages.GetForCulture(LocalizationKeys.ClothingSearchNextPage, culture),
                    Messages.GetForCulture(LocalizationKeys.ClothingSearchPageUnavailable, culture),
                    Messages.GetForCulture(LocalizationKeys.ClothingSearchPageStale, culture),
                    Messages.GetForCulture(LocalizationKeys.ClothingSearchCriteriaRejected, culture));
                return ActivatorUtilities.CreateInstance<ClothingSearchModule>(provider, extraction, runtime,
                    Messages.GetForCulture(LocalizationKeys.ClothingSearchHelp, culture),
                    Messages.GetForCulture(LocalizationKeys.ClothingSearchClarifyIntent, culture),
                    Messages.GetForCulture(LocalizationKeys.ClothingSearchNoProducts, culture),
                    Messages.GetForCulture(LocalizationKeys.ClothingSearchResults, culture), labels);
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
        services.AddSingleton<LlmCallExecutor>();
        services.AddSingleton<PromptOrchestrator>();
    }

    private static ChatRuntimeRevisionDto AddBenchmarkPolicy(IServiceProvider provider, ChatRuntimeRevisionDto runtime, LlmConnectionOptions connection)
    {
        var sessions = provider.GetRequiredService<IOptions<SessionsOptions>>().Value;
        var catalog = provider.GetRequiredService<IOptions<ElasticsearchOptions>>().Value;
        runtime = runtime with { CatalogIndexName = catalog.Enabled ? SeedGenerator.IndexFor(catalog.CatalogSearchProfile) : null };
        if (sessions is not { Enabled: true, Scope: SessionDataScope.Benchmark } || catalog.CatalogSearchProfile != CatalogSeedProfile.Benchmark)
        {
            return runtime;
        }

        var route = new ModelRouteDto(runtime.ModuleId, runtime.ConnectionId, runtime.Provider, runtime.ModelId);
        var policy = provider.GetRequiredService<SessionService>().GetModelPolicy(route, runtime.UseChatGPT);
        var output = Math.Min(runtime.MaxTokens ?? policy.MaxOutputTokens, policy.MaxOutputTokens);
        var input = Math.Min(policy.ContextWindowTokens - output, policy.Tariff?.MaxInputTokens ?? int.MaxValue);
        var context = sessions.Budget is null ? ClothingSearchModule.ContextPolicyRevision
            : ClothingSearchModule.ContextPolicyRevision + "/" + Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(sessions.Budget)));
        return runtime with
        {
            BenchmarkPolicy = new(context, policy.ContextWindowTokens, input, runtime.UseChatGPT ? null : output,
                policy.Tariff?.Revision, LlmConnectionValidation.IsOllama(connection) ? false : null)
        };
    }

    public static void RegisterCatalogPreparation(HostApplicationBuilder builder, IConfiguration settings, CatalogSeedProfile catalog)
    {
        RegisterLocalData(builder.Services, settings, initializeDefault: true);
        ElasticsearchRegistration.Register(builder.Services, settings, catalog, prepare: true);
    }

    private static void RegisterListener(WebApplicationBuilder builder, IConfiguration settings)
    {
        builder.WebHost.PreferHostingUrls(false);
        var services = builder.Services;
        services.AddOptions<ApiOptions>()
            .Bind(settings.GetSection(ApiOptions.SectionName), options => options.ErrorOnUnknownConfiguration = true)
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
