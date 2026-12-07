namespace AICore.API.DependencyInjection;

internal static class ServiceRegistration
{
    private const string OllamaProvider = "Ollama";
    private const string OpenAiProvider = "OpenAI";
    private const string NoAuthentication = "None";
    private const string ClothingIndexPrefix = "iacore-";
    private static readonly TimeSpan ChatGptHttpTimeout = TimeSpan.FromSeconds(30);

    public static void Register(WebApplicationBuilder builder, IConfiguration appConfiguration)
    {
        var services = builder.Services;
        services.AddOptions<ApiOptions>()
            .Bind(appConfiguration.GetRequiredSection(ApiOptions.SectionName), options => options.ErrorOnUnknownConfiguration = true)
            .Validate(settings => settings.HasLoopbackHttpAddress(), "Api:BaseUrl must be an absolute loopback HTTP address.")
            .ValidateOnStart();
        services.AddOptions<LocalizationOptions>()
            .Bind(appConfiguration.GetSection(LocalizationOptions.SectionName), options => options.ErrorOnUnknownConfiguration = true)
            .ValidateOnStart();
        RegisterElasticsearch(services, appConfiguration);
        services.AddOptions<List<LlmConnectionOptions>>()
            .Configure(connections =>
            {
                var configuration = ReadConfiguration("llm-connections.json", LlmConnectionOptions.SectionName, HasConnectionsShape);
                configuration.GetRequiredSection(LlmConnectionOptions.SectionName)
                    .Bind(connections, options => options.ErrorOnUnknownConfiguration = true);
                foreach (var connection in connections)
                {
                    var keyPath = ConfigurationPath.Combine(LlmConnectionOptions.SectionName, connection.Id, nameof(LlmConnectionOptions.ApiKey));
                    connection.ApiKey = builder.Configuration[keyPath] ?? string.Empty;
                }
            })
            .Validate(ValidateConnections)
            .ValidateOnStart();
        services.AddOptions<ActiveModulesOptions>()
            .Configure(configuration =>
            {
                try
                {
                    ReadConfiguration("active-modules.json", ActiveModulesOptions.SectionName, HasActiveModulesShape)
                        .GetRequiredSection(ActiveModulesOptions.SectionName)
                        .Bind(configuration, options => options.ErrorOnUnknownConfiguration = true);
                }
                catch (Exception exception) when (exception is InvalidDataException or IOException or UnauthorizedAccessException)
                {
                    throw new ActiveModulesConfigurationException(LocalizationKeys.ActiveModulesInvalid);
                }
            })
            .Validate<IServiceProviderIsKeyedService, IOptionsMonitor<List<LlmConnectionOptions>>>(ValidateActiveModules)
            .ValidateOnStart();

        services.AddSingleton(provider =>
        {
            var active = provider.GetRequiredService<IOptionsMonitor<ActiveModulesOptions>>().CurrentValue.Chat[0];
            return provider.GetRequiredService<IOptionsMonitor<List<LlmConnectionOptions>>>().CurrentValue.Single(connection =>
                string.Equals(connection.Id, active.ConnectionId, StringComparison.OrdinalIgnoreCase));
        });

        builder.WebHost.PreferHostingUrls(false);
        services.AddOptions<KestrelServerOptions>().Configure<IOptionsMonitor<ApiOptions>>((server, settings) =>
        {
            var address = settings.CurrentValue.BaseUrl;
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
        services.AddOptions<HostFilteringOptions>().Configure<IOptionsMonitor<ApiOptions>>((hosts, settings) =>
        {
            hosts.AllowedHosts = [settings.CurrentValue.BaseUrl.Host];
            hosts.AllowEmptyHosts = false;
        });

        services.AddSingleton(provider =>
        {
            var connection = provider.GetRequiredService<LlmConnectionOptions>();
            var moduleId = provider.GetRequiredService<PromptOrchestrator>().ActiveModuleId;
            return new ActiveModuleDto(moduleId, connection.Provider, connection.ModelId);
        });
        RegisterLlmClients(services);
        services.AddKeyedTransient<IChatModule>(ClothingSearchModule.ModuleId.ToUpperInvariant(), (provider, _) =>
        {
            var culture = provider.GetRequiredService<IOptions<LocalizationOptions>>().Value.GetCulture();
            return new ClothingSearchModule(provider.GetRequiredService<ILLMClient>(),
                provider.GetRequiredService<IClothingProductSearch>(), Messages.GetForCulture(LocalizationKeys.ClothingSearchClarifyIntent, culture));
        });
        services.AddTransient(provider => new PromptOrchestrator(provider.GetKeyedServices<IChatModule>(KeyedService.AnyKey),
            provider.GetRequiredService<IOptionsMonitor<ActiveModulesOptions>>().CurrentValue));
        services.AddTransient<ChatFeature>();
        services.AddControllers();
        services.AddSignalR(options => options.EnableDetailedErrors = false);
        services.AddOpenApi();
    }

    private static void RegisterLlmClients(IServiceCollection services)
    {
        services.AddHttpClient<ChatGptAuthentication>(client => client.Timeout = ChatGptHttpTimeout)
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
            .RemoveAllLoggers();
        services.AddHttpClient(nameof(ILLMClient), (provider, client) =>
        {
            var connection = provider.GetRequiredService<LlmConnectionOptions>();
            var endpoint = connection.Endpoint;
            client.BaseAddress = endpoint.AbsoluteUri.EndsWith('/') ? endpoint : new Uri($"{endpoint.AbsoluteUri}/");
            // The OpenAI adapter owns a deadline that also covers reading the response stream.
            client.Timeout = string.Equals(connection.Provider, OpenAiProvider, StringComparison.OrdinalIgnoreCase)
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
            string.Equals(provider.GetRequiredService<LlmConnectionOptions>().Provider, OpenAiProvider, StringComparison.OrdinalIgnoreCase)
                ? provider.GetRequiredService<OpenAiClient>()
                : provider.GetRequiredService<OllamaClient>());
    }

    private static void RegisterElasticsearch(IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<ElasticsearchOptions>()
            .Bind(configuration.GetRequiredSection(ElasticsearchOptions.SectionName), options => options.ErrorOnUnknownConfiguration = true)
            .Validate(settings => settings.Endpoint is { IsAbsoluteUri: true } endpoint && endpoint is
                { IsLoopback: true, Scheme: "http" or "https", Port: > 0, AbsolutePath: "/", UserInfo: "", Query: "", Fragment: "" },
                "Elasticsearch:Endpoint must be an absolute loopback HTTP(S) address without credentials or a path.")
            .Validate(settings => settings.AuthenticationType == NoAuthentication,
                "Elasticsearch:AuthenticationType must be None for the local clothing index.")
            .Validate(settings => settings.RequestTimeoutSeconds is > 0 and <= int.MaxValue / 1000,
                "Elasticsearch:RequestTimeoutSeconds must be positive and within the HTTP client limit.")
            .Validate(settings => settings.Indices is { ClothingProducts: { Length: <= 255 } index }
                && index.Length > ClothingIndexPrefix.Length && index.StartsWith(ClothingIndexPrefix, StringComparison.Ordinal)
                && index.All(character => char.IsAsciiLetterLower(character) || char.IsAsciiDigit(character) || character == '-'),
                "Elasticsearch:Indices:ClothingProducts must be a concrete lowercase iacore-* index name.")
            .ValidateOnStart();
        services.AddSingleton(provider =>
        {
            var settings = provider.GetRequiredService<IOptions<ElasticsearchOptions>>().Value;
            var endpoint = settings.Endpoint ?? throw new InvalidOperationException("The Elasticsearch endpoint is missing.");
            return new ElasticsearchClient(new ElasticsearchClientSettings(endpoint)
                .DisableAutomaticProxyDetection(true)
                .MaximumRetries(0)
                .RequestTimeout(TimeSpan.FromSeconds(settings.RequestTimeoutSeconds)));
        });
        services.AddSingleton<IClothingProductSearch>(provider =>
        {
            var settings = provider.GetRequiredService<IOptions<ElasticsearchOptions>>().Value;
            return new ClothingProductSearch(provider.GetRequiredService<ElasticsearchClient>(),
                settings.Indices.ClothingProducts, settings.Enabled);
        });
        services.AddSingleton(provider => new ClothingCatalogImporter(provider.GetRequiredService<ElasticsearchClient>(),
            provider.GetRequiredService<IOptions<ElasticsearchOptions>>().Value.Indices.ClothingProducts));
    }

    private static bool ValidateActiveModules(ActiveModulesOptions configuration, IServiceProviderIsKeyedService modules,
        IOptionsMonitor<List<LlmConnectionOptions>> connections)
    {
        if (configuration.Chat.Count == 0)
        {
            throw new ActiveModulesConfigurationException(LocalizationKeys.ActiveModulesEmpty);
        }

        var ids = new List<string>(configuration.Chat.Count);
        foreach (var module in configuration.Chat)
        {
            if (string.IsNullOrWhiteSpace(module.Id))
            {
                throw new ActiveModulesConfigurationException(LocalizationKeys.ActiveModulesMissingId);
            }

            if (string.IsNullOrWhiteSpace(module.ConnectionId))
            {
                throw new ActiveModulesConfigurationException(LocalizationKeys.ActiveModulesMissingConnectionId);
            }

            if (ids.Contains(module.Id, StringComparer.OrdinalIgnoreCase))
            {
                throw new ActiveModulesConfigurationException(LocalizationKeys.ActiveModulesDuplicateId);
            }

            ids.Add(module.Id);
        }

        if (configuration.Chat.Count > 1)
        {
            throw new ActiveModulesConfigurationException(LocalizationKeys.ActiveModulesMultiple);
        }

        var active = configuration.Chat[0];
        if (!modules.IsKeyedService(typeof(IChatModule), active.Id.ToUpperInvariant()))
        {
            throw new ActiveModulesConfigurationException(LocalizationKeys.ActiveModulesNotRegistered);
        }

        var connection = connections.CurrentValue.Find(candidate =>
            string.Equals(candidate.Id, active.ConnectionId, StringComparison.OrdinalIgnoreCase));
        if (connection is null)
        {
            throw new ActiveModulesConfigurationException(LocalizationKeys.ActiveModulesConnectionNotFound);
        }

        if (!connection.Enabled)
        {
            throw new ActiveModulesConfigurationException(LocalizationKeys.ActiveModulesConnectionDisabled);
        }

        return true;
    }

    private static bool ValidateConnections(List<LlmConnectionOptions> connections)
    {
        // Connection lists are not bounded. Detect duplicate IDs in one pass.
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var connection in connections)
        {
            if (string.IsNullOrWhiteSpace(connection.Id) || !ids.Add(connection.Id))
            {
                throw new InvalidOperationException("llm-connections.json requires unique, non-empty connection IDs.");
            }

            var isOpenAi = string.Equals(connection.Provider, OpenAiProvider, StringComparison.OrdinalIgnoreCase);
            var isOllama = string.Equals(connection.Provider, OllamaProvider, StringComparison.OrdinalIgnoreCase);
            if (string.IsNullOrWhiteSpace(connection.Provider) || (connection.Enabled && !isOpenAi && !isOllama))
            {
                throw new InvalidOperationException("Enabled LLM connections must use the Ollama or OpenAI provider.");
            }

            if (string.IsNullOrWhiteSpace(connection.ModelId))
            {
                throw new InvalidOperationException("llm-connections.json requires a ModelId for each connection.");
            }

            if (connection.Endpoint is not
                { IsAbsoluteUri: true, Scheme: "http" or "https", UserInfo: "", Query: "", Fragment: "" })
            {
                throw new InvalidOperationException("llm-connections.json requires absolute HTTP(S) endpoints without credentials, queries or fragments.");
            }

            if (connection.TimeoutSeconds is <= 0 or > int.MaxValue / 1000 || (connection.Enabled && connection.TimeoutSeconds is null))
            {
                throw new InvalidOperationException("TimeoutSeconds must be positive, within the HTTP client limit, and present for enabled connections.");
            }

            if (connection.ApiKey.Length > 0)
            {
                if (connection.UseChatGPT)
                {
                    throw new InvalidOperationException("ApiKey and UseChatGPT are mutually exclusive.");
                }

                if (connection.ApiKey.Any(character => !char.IsAscii(character) || char.IsControl(character) || char.IsWhiteSpace(character)))
                {
                    throw new InvalidOperationException("The configured LLM API key contains invalid characters.");
                }

                if (connection.Endpoint.Scheme != Uri.UriSchemeHttps && !connection.Endpoint.IsLoopback)
                {
                    throw new InvalidOperationException("LLM API keys require HTTPS for non-loopback endpoints.");
                }
            }

            if (connection.UseChatGPT && (!isOpenAi || !OpenAiClient.IsPlanEndpoint(connection.Endpoint)))
            {
                throw new InvalidOperationException("UseChatGPT requires the official OpenAI Responses endpoint.");
            }

            if (connection.UseChatGPT && (connection.Temperature is not null || connection.MaxTokens is not null))
            {
                throw new InvalidOperationException("The ChatGPT plan does not support Temperature or MaxTokens.");
            }

            if ((connection.Temperature is double temperature && (!double.IsFinite(temperature) || temperature < 0))
                || connection.MaxTokens is <= 0)
            {
                throw new InvalidOperationException("Temperature must be finite and non-negative, and MaxTokens must be positive.");
            }

            if (connection.Enabled && isOllama && (connection.Temperature is null || connection.MaxTokens is null))
            {
                throw new InvalidOperationException("An enabled Ollama connection requires finite, non-negative Temperature and positive MaxTokens.");
            }
        }

        return true;
    }

    private static IConfigurationRoot ReadConfiguration(string fileName, string sectionName, Func<JsonElement, bool> hasExpectedShape)
    {
        using var file = File.OpenRead(Path.Combine(AppContext.BaseDirectory, "Configurations", fileName));
        try
        {
            using var json = JsonDocument.Parse(file, new JsonDocumentOptions { AllowDuplicateProperties = false });
            if (json.RootElement.ValueKind != JsonValueKind.Object || json.RootElement.GetPropertyCount() != 1
                || !json.RootElement.TryGetProperty(sectionName, out var section) || !hasExpectedShape(section))
            {
                throw new JsonException();
            }

            file.Position = 0;
            return new ConfigurationBuilder().AddJsonStream(file).Build();
        }
        catch (Exception exception) when (exception is JsonException or FormatException)
        {
            throw new InvalidDataException($"{fileName} must contain only a valid {sectionName} section.");
        }
    }

    private static bool HasActiveModulesShape(JsonElement section)
    {
        return section.ValueKind == JsonValueKind.Object && section.GetPropertyCount() == 1
            && section.TryGetProperty(ActiveModuleOptions.SectionName, out var chat) && chat.ValueKind == JsonValueKind.Array
            && chat.EnumerateArray().All(module => module.ValueKind == JsonValueKind.Object && module.GetPropertyCount() == 2
                && module.TryGetProperty(nameof(ActiveModuleOptions.Id), out var id) && id.ValueKind == JsonValueKind.String
                && module.TryGetProperty(nameof(ActiveModuleOptions.ConnectionId), out var connectionId) && connectionId.ValueKind == JsonValueKind.String);
    }

    private static bool HasConnectionsShape(JsonElement section)
    {
        if (section.ValueKind != JsonValueKind.Array)
        {
            return false;
        }

        string[] requiredTextFields =
        [
            nameof(LlmConnectionOptions.Id),
            nameof(LlmConnectionOptions.Provider),
            nameof(LlmConnectionOptions.Endpoint),
            nameof(LlmConnectionOptions.ModelId)
        ];
        foreach (var connection in section.EnumerateArray())
        {
            if (connection.ValueKind != JsonValueKind.Object
                || !connection.TryGetProperty(nameof(LlmConnectionOptions.Enabled), out _)
                || !connection.TryGetProperty(nameof(LlmConnectionOptions.ApiKey), out _)
                || !connection.TryGetProperty(nameof(LlmConnectionOptions.UseChatGPT), out _)
                || requiredTextFields.Any(field => !connection.TryGetProperty(field, out _)))
            {
                return false;
            }

            foreach (var property in connection.EnumerateObject())
            {
                var valid = property.Name switch
                {
                    nameof(LlmConnectionOptions.Enabled) or nameof(LlmConnectionOptions.UseChatGPT) =>
                        property.Value.ValueKind is JsonValueKind.True or JsonValueKind.False,
                    nameof(LlmConnectionOptions.ApiKey) => property.Value.ValueKind == JsonValueKind.String
                        && property.Value.GetString() == string.Empty,
                    nameof(LlmConnectionOptions.Endpoint) => property.Value.ValueKind == JsonValueKind.String
                        && Uri.TryCreate(property.Value.GetString(), UriKind.RelativeOrAbsolute, out _),
                    nameof(LlmConnectionOptions.Temperature) => property.Value.ValueKind == JsonValueKind.Number,
                    nameof(LlmConnectionOptions.MaxTokens) or nameof(LlmConnectionOptions.TimeoutSeconds) =>
                        property.Value.ValueKind == JsonValueKind.Number && property.Value.TryGetInt32(out _),
                    _ => requiredTextFields.Contains(property.Name, StringComparer.Ordinal) && property.Value.ValueKind == JsonValueKind.String
                };
                if (!valid)
                {
                    return false;
                }
            }
        }

        return true;
    }
}
