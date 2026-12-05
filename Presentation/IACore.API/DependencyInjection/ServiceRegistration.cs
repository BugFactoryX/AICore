using System.Collections.Generic;
using System.Net;
using IACore.BusinessLogic.Features.Chat;
using IACore.LLMClients.Clients.Ollama;
using IACore.LLMClients.Configurations;
using IACore.Modules.Abstractions;
using IACore.Modules.Modules.ClothingSearch;
using IACore.Modules.Modules.ClothingSearch.Plugins;
using Microsoft.AspNetCore.HostFiltering;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.Configuration;

namespace IACore.API.DependencyInjection;

internal static class ServiceRegistration
{
    private const string OllamaProvider = "Ollama";
    private const string NoAuthentication = "None";

    public static void Register(WebApplicationBuilder builder, IConfiguration appConfiguration)
    {
        var services = builder.Services;
        services.AddOptions<ApiSettings>()
            .Bind(appConfiguration.GetRequiredSection(ApiSettings.SectionName), options => options.ErrorOnUnknownConfiguration = true)
            .Validate(settings => settings.HasLoopbackHttpAddress(), "Api:BaseUrl must be an absolute loopback HTTP address.")
            .ValidateOnStart();
        services.AddOptions<LocalizationSettings>()
            .Bind(appConfiguration.GetSection(LocalizationSettings.SectionName), options => options.ErrorOnUnknownConfiguration = true)
            .ValidateOnStart();
        services.AddOptions<List<LlmConnectionConfiguration>>()
            .Configure(connections => ReadConfiguration("llm-connections.json", LlmConnectionConfiguration.SectionName, HasConnectionsShape)
                .GetRequiredSection(LlmConnectionConfiguration.SectionName)
                .Bind(connections, options => options.ErrorOnUnknownConfiguration = true))
            .Validate(ValidateConnections)
            .ValidateOnStart();
        services.AddOptions<ActiveModulesConfiguration>()
            .Configure(configuration =>
            {
                try
                {
                    ReadConfiguration("active-modules.json", ActiveModulesConfiguration.SectionName, HasActiveModulesShape)
                        .GetRequiredSection(ActiveModulesConfiguration.SectionName)
                        .Bind(configuration, options => options.ErrorOnUnknownConfiguration = true);
                }
                catch (Exception exception) when (exception is InvalidDataException or IOException or UnauthorizedAccessException)
                {
                    throw new ActiveModulesConfigurationException(LocalizationKeys.ActiveModulesInvalid);
                }
            })
            .Validate<IServiceProviderIsKeyedService, IOptionsMonitor<List<LlmConnectionConfiguration>>>(ValidateActiveModules)
            .ValidateOnStart();

        services.AddSingleton(provider =>
        {
            var active = provider.GetRequiredService<IOptionsMonitor<ActiveModulesConfiguration>>().CurrentValue.Chat[0];
            return provider.GetRequiredService<IOptionsMonitor<List<LlmConnectionConfiguration>>>().CurrentValue.Single(connection =>
                string.Equals(connection.Id, active.ConnectionId, StringComparison.OrdinalIgnoreCase));
        });

        builder.WebHost.PreferHostingUrls(false);
        services.AddOptions<KestrelServerOptions>().Configure<IOptionsMonitor<ApiSettings>>((server, settings) =>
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
        services.AddOptions<HostFilteringOptions>().Configure<IOptionsMonitor<ApiSettings>>((hosts, settings) =>
        {
            hosts.AllowedHosts = [settings.CurrentValue.BaseUrl.Host];
            hosts.AllowEmptyHosts = false;
        });

        services.AddSingleton(provider =>
        {
            var connection = provider.GetRequiredService<LlmConnectionConfiguration>();
            var moduleId = provider.GetRequiredService<PromptOrchestrator>().ActiveModuleId;
            return new ActiveModuleDto(moduleId, connection.Provider, connection.ModelId);
        });
        services.AddHttpClient<ILLMClient, OllamaClient>((provider, client) =>
        {
            var connection = provider.GetRequiredService<LlmConnectionConfiguration>();
            var endpoint = connection.Endpoint;
            client.BaseAddress = endpoint.AbsoluteUri.EndsWith('/') ? endpoint : new Uri($"{endpoint.AbsoluteUri}/");
            client.Timeout = TimeSpan.FromSeconds(connection.TimeoutSeconds!.Value);
        }).RemoveAllLoggers();
        services.AddTransient<ClothingSearchPlugin>();
        services.AddKeyedTransient<IChatModule, ClothingSearchModule>(ClothingSearchModule.ModuleId.ToUpperInvariant());
        services.AddTransient(provider => new PromptOrchestrator(provider.GetKeyedServices<IChatModule>(KeyedService.AnyKey),
            provider.GetRequiredService<IOptionsMonitor<ActiveModulesConfiguration>>().CurrentValue));
        services.AddTransient<ChatFeature>();
        services.AddControllers();
        services.AddSignalR(options => options.EnableDetailedErrors = false);
        services.AddOpenApi();
    }

    private static bool ValidateActiveModules(ActiveModulesConfiguration configuration, IServiceProviderIsKeyedService modules,
        IOptionsMonitor<List<LlmConnectionConfiguration>> connections)
    {
        if (configuration.Chat.Length == 0)
        {
            throw new ActiveModulesConfigurationException(LocalizationKeys.ActiveModulesEmpty);
        }

        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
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

            if (!ids.Add(module.Id))
            {
                throw new ActiveModulesConfigurationException(LocalizationKeys.ActiveModulesDuplicateId);
            }
        }

        if (configuration.Chat.Length > 1)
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

    private static bool ValidateConnections(List<LlmConnectionConfiguration> connections)
    {
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var connection in connections)
        {
            if (string.IsNullOrWhiteSpace(connection.Id) || !ids.Add(connection.Id))
            {
                throw new InvalidOperationException("llm-connections.json requires unique, non-empty connection IDs.");
            }

            if (string.IsNullOrWhiteSpace(connection.Provider) || string.IsNullOrWhiteSpace(connection.AuthenticationType))
            {
                throw new InvalidOperationException("llm-connections.json requires a provider and authentication type for each connection.");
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

            if (!connection.Enabled)
            {
                continue;
            }

            if (!string.Equals(connection.Provider, OllamaProvider, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException("Only Ollama connections can be enabled in llm-connections.json.");
            }

            if (!string.Equals(connection.AuthenticationType, NoAuthentication, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException("llm-connections.json requires AuthenticationType 'None' for Ollama.");
            }

            if (string.IsNullOrWhiteSpace(connection.ModelId))
            {
                throw new InvalidOperationException("llm-connections.json requires a ModelId for each enabled connection.");
            }

            if (connection.Temperature is not double temperature || !double.IsFinite(temperature)
                || temperature < 0 || connection.MaxTokens is not > 0)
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
            && section.TryGetProperty(nameof(ActiveModulesConfiguration.Chat), out var chat) && chat.ValueKind == JsonValueKind.Array
            && chat.EnumerateArray().All(module => module.ValueKind == JsonValueKind.Object && module.GetPropertyCount() == 2
                && module.TryGetProperty(nameof(ActiveModuleConfiguration.Id), out var id) && id.ValueKind == JsonValueKind.String
                && module.TryGetProperty(nameof(ActiveModuleConfiguration.ConnectionId), out var connectionId) && connectionId.ValueKind == JsonValueKind.String);
    }

    private static bool HasConnectionsShape(JsonElement section)
    {
        if (section.ValueKind != JsonValueKind.Array)
        {
            return false;
        }

        string[] requiredTextFields =
        [
            nameof(LlmConnectionConfiguration.Id),
            nameof(LlmConnectionConfiguration.Provider),
            nameof(LlmConnectionConfiguration.Endpoint),
            nameof(LlmConnectionConfiguration.ModelId),
            nameof(LlmConnectionConfiguration.AuthenticationType)
        ];
        foreach (var connection in section.EnumerateArray())
        {
            if (connection.ValueKind != JsonValueKind.Object
                || !connection.TryGetProperty(nameof(LlmConnectionConfiguration.Enabled), out _)
                || requiredTextFields.Any(field => !connection.TryGetProperty(field, out _)))
            {
                return false;
            }

            foreach (var property in connection.EnumerateObject())
            {
                var valid = property.Name switch
                {
                    nameof(LlmConnectionConfiguration.Enabled) => property.Value.ValueKind is JsonValueKind.True or JsonValueKind.False,
                    nameof(LlmConnectionConfiguration.Endpoint) => property.Value.ValueKind == JsonValueKind.String
                        && Uri.TryCreate(property.Value.GetString(), UriKind.RelativeOrAbsolute, out _),
                    nameof(LlmConnectionConfiguration.Temperature) => property.Value.ValueKind == JsonValueKind.Number,
                    nameof(LlmConnectionConfiguration.MaxTokens) or nameof(LlmConnectionConfiguration.TimeoutSeconds) =>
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
