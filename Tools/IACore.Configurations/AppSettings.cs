namespace IACore.Configurations;

public static class AppSettings
{
    public static IConfigurationRoot Load()
    {
        using var file = File.OpenRead(Path.Combine(AppContext.BaseDirectory, "Configurations", "appsettings.json"));
        try
        {
            using var json = JsonDocument.Parse(file, new JsonDocumentOptions { AllowDuplicateProperties = false });
            var root = json.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty(ApiSettings.SectionName, out var api) || api.ValueKind != JsonValueKind.Object
                || api.GetPropertyCount() != 1
                || !api.TryGetProperty(nameof(ApiSettings.BaseUrl), out var url) || url.ValueKind != JsonValueKind.String
                || !Uri.TryCreate(url.GetString(), UriKind.RelativeOrAbsolute, out _))
            {
                throw new JsonException();
            }

            foreach (var section in root.EnumerateObject())
            {
                if (section.Name == ApiSettings.SectionName)
                {
                    continue;
                }

                if (section.Name == ElasticsearchSettings.SectionName && section.Value.ValueKind == JsonValueKind.Object)
                {
                    continue;
                }

                if (section.Name != LocalizationSettings.SectionName || section.Value.ValueKind != JsonValueKind.Object)
                {
                    throw new JsonException();
                }

                foreach (var property in section.Value.EnumerateObject())
                {
                    if (property.Name != nameof(LocalizationSettings.DefaultCulture) || property.Value.ValueKind != JsonValueKind.String)
                    {
                        throw new JsonException();
                    }
                }
            }

            file.Position = 0;
            return new ConfigurationBuilder().AddJsonStream(file).Build();
        }
        catch (Exception exception) when (exception is JsonException or FormatException)
        {
            throw new InvalidDataException("appsettings.json contains invalid or unknown settings.");
        }
    }
}
