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
            var dataRoot = Environment.GetEnvironmentVariable($"{LocalDataOptions.SectionName}__{nameof(LocalDataOptions.RootPath)}");
            if (!string.IsNullOrEmpty(dataRoot))
            {
                var path = ConfigurationPath.Combine(LocalDataOptions.SectionName, nameof(LocalDataOptions.RootPath));
                configuration.AddInMemoryCollection([new KeyValuePair<string, string?>(path, dataRoot)]);
            }

            foreach (var option in new[] { nameof(ElasticsearchOptions.CatalogSeedProfile), nameof(ElasticsearchOptions.CatalogSearchProfile) })
            {
                var profile = Environment.GetEnvironmentVariable($"{ElasticsearchOptions.SectionName}__{option}");
                if (!string.IsNullOrEmpty(profile))
                {
                    var path = ConfigurationPath.Combine(ElasticsearchOptions.SectionName, option);
                    configuration.AddInMemoryCollection([new KeyValuePair<string, string?>(path, profile)]);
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
        root.TryGetProperty(ApiOptions.SectionName, out var api) && api.ValueKind == JsonValueKind.Object
        && api.GetPropertyCount() == 1
        && api.TryGetProperty(nameof(ApiOptions.BaseUrl), out var url) && url.ValueKind == JsonValueKind.String
        && Uri.TryCreate(url.GetString(), UriKind.RelativeOrAbsolute, out _);
}
