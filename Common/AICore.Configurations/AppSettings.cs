namespace AICore.Configurations;

public static class AppSettings
{
    public static IConfigurationRoot Load() => Load(requireApi: true);

    public static IConfigurationRoot LoadForAdministration() => Load(requireApi: false);

    private static IConfigurationRoot Load(bool requireApi)
    {
        using var file = File.OpenRead(Path.Combine(AppContext.BaseDirectory, "Configurations", "appsettings.json"));
        try
        {
            using var json = JsonDocument.Parse(file, new JsonDocumentOptions { AllowDuplicateProperties = false });
            var root = json.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || (requireApi && !HasApiConfiguration(root)))
            {
                throw new JsonException();
            }

            foreach (var section in root.EnumerateObject())
            {
                if (section.Name == ApiOptions.SectionName)
                {
                    continue;
                }

                if ((section.Name is ElasticsearchOptions.SectionName or LocalDataOptions.SectionName or SessionsOptions.SectionName)
                    && section.Value.ValueKind == JsonValueKind.Object)
                {
                    if (section.Name == LocalDataOptions.SectionName)
                    {
                        foreach (var property in section.Value.EnumerateObject())
                        {
                            if (string.Equals(property.Name, nameof(LocalDataOptions.RootPath), StringComparison.OrdinalIgnoreCase)
                                && property.Value.ValueKind != JsonValueKind.String)
                            {
                                throw new JsonException();
                            }
                        }
                    }

                    continue;
                }

                if (section.Name != LocalizationOptions.SectionName || section.Value.ValueKind != JsonValueKind.Object)
                {
                    throw new JsonException();
                }

                foreach (var property in section.Value.EnumerateObject())
                {
                    if (property.Name != nameof(LocalizationOptions.DefaultCulture) || property.Value.ValueKind != JsonValueKind.String)
                    {
                        throw new JsonException();
                    }
                }
            }

            file.Position = 0;
            var configuration = new ConfigurationBuilder().AddJsonStream(file);
            (string Section, string Name)[] processOptions =
            [
                (ApiOptions.SectionName, nameof(ApiOptions.BaseUrl)),
                (LocalDataOptions.SectionName, nameof(LocalDataOptions.RootPath)),
                (ElasticsearchOptions.SectionName, nameof(ElasticsearchOptions.Endpoint)),
                (ElasticsearchOptions.SectionName, nameof(ElasticsearchOptions.CatalogSeedProfile)),
                (ElasticsearchOptions.SectionName, nameof(ElasticsearchOptions.CatalogSearchProfile))
            ];
            foreach (var (section, name) in processOptions)
            {
                var value = Environment.GetEnvironmentVariable($"{section}__{name}");
                if (value is not null)
                {
                    configuration.AddInMemoryCollection([new KeyValuePair<string, string?>(ConfigurationPath.Combine(section, name), value)]);
                }
            }

            return configuration.Build();
        }
        catch (Exception exception) when (exception is JsonException or FormatException)
        {
            throw new InvalidDataException("appsettings.json contains invalid or unknown settings.");
        }
    }

    private static bool HasApiConfiguration(JsonElement root) =>
        !root.TryGetProperty(ApiOptions.SectionName, out var api) || api.ValueKind == JsonValueKind.Object
        && api.GetPropertyCount() == 1
        && api.TryGetProperty(nameof(ApiOptions.BaseUrl), out var url) && url.ValueKind == JsonValueKind.String
        && Uri.TryCreate(url.GetString(), UriKind.RelativeOrAbsolute, out _);
}
