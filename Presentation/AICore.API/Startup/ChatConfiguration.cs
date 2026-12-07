namespace AICore.API.Startup;

internal static class ChatConfiguration
{
    private const string ConnectionsFile = "llm-connections.json";
    private const string ModulesFile = "active-modules.json";

    public static async Task<ConfigurationManager> LoadAsync(CancellationToken cancellationToken)
    {
        var settings = new ConfigurationManager();
        try
        {
            await AddValidatedSectionAsync(settings, ConnectionsFile, LlmConnectionOptions.SectionName, HasConnectionsShape, cancellationToken);
            try
            {
                await AddValidatedSectionAsync(settings, ModulesFile, ActiveModulesOptions.SectionName, HasActiveModulesShape, cancellationToken);
            }
            catch (Exception exception) when (exception is OptionsValidationException or IOException or UnauthorizedAccessException)
            {
                throw new ActiveModulesConfigurationException(LocalizationKeys.ActiveModulesInvalid);
            }

            return settings;
        }
        catch
        {
            settings.Dispose();
            throw;
        }
    }

    public static void Register(IServiceCollection services, IConfiguration settings, IConfiguration credentials, bool requireRegisteredModule)
    {
        services.AddOptions<List<LlmConnectionOptions>>()
            .Bind(settings.GetRequiredSection(LlmConnectionOptions.SectionName), options => options.ErrorOnUnknownConfiguration = true)
            .PostConfigure(connections =>
            {
                foreach (var connection in connections)
                {
                    var path = ConfigurationPath.Combine(LlmConnectionOptions.SectionName, connection.Id, nameof(LlmConnectionOptions.ApiKey));
                    connection.ApiKey = credentials[path] ?? string.Empty;
                }
            })
            .Validate(connections =>
            {
                var failure = LlmConnectionValidation.FindError(connections);
                if (failure is not null)
                {
                    throw new OptionsValidationException(Options.DefaultName, typeof(List<LlmConnectionOptions>), [failure]);
                }

                return true;
            })
            .ValidateOnStart();

        services.AddOptions<ActiveModulesOptions>()
            .Bind(settings.GetRequiredSection(ActiveModulesOptions.SectionName), options => options.ErrorOnUnknownConfiguration = true)
            .Validate<IServiceProviderIsKeyedService, IOptionsMonitor<List<LlmConnectionOptions>>>((active, modules, connections) =>
                ValidateActiveModules(active, requireRegisteredModule ? modules : null, connections))
            .ValidateOnStart();
        services.AddSingleton(provider =>
        {
            var active = provider.GetRequiredService<IOptionsMonitor<ActiveModulesOptions>>().CurrentValue.Chat[0];
            return provider.GetRequiredService<IOptionsMonitor<List<LlmConnectionOptions>>>().CurrentValue.Single(connection =>
                string.Equals(connection.Id, active.ConnectionId, StringComparison.OrdinalIgnoreCase));
        });
    }

    private static bool ValidateActiveModules(ActiveModulesOptions configuration, IServiceProviderIsKeyedService? modules,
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
        if (modules is not null && !modules.IsKeyedService(typeof(IChatModule), active.Id.ToUpperInvariant()))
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

    private static async Task AddValidatedSectionAsync(ConfigurationManager settings, string fileName, string sectionName,
        Func<JsonElement, bool> hasExpectedShape, CancellationToken cancellationToken)
    {
        var path = Path.Combine(AppContext.BaseDirectory, "Configurations", fileName);
        var bytes = await File.ReadAllBytesAsync(path, cancellationToken);
        try
        {
            using var stream = new MemoryStream(bytes, writable: false);
            using var json = JsonDocument.Parse(stream, new JsonDocumentOptions { AllowDuplicateProperties = false });
            if (json.RootElement.ValueKind != JsonValueKind.Object || json.RootElement.GetPropertyCount() != 1
                || !json.RootElement.TryGetProperty(sectionName, out var section) || !hasExpectedShape(section))
            {
                throw new JsonException();
            }

            stream.Position = 0;
            settings.AddJsonStream(stream);
        }
        catch (Exception exception) when (exception is JsonException or FormatException)
        {
            throw new OptionsValidationException(Options.DefaultName, typeof(ChatConfiguration),
                [$"{fileName} must contain only a valid {sectionName} section."]);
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
