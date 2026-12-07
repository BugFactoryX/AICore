namespace AICore.API.Commands.Catalog;

internal static class ClothingCatalogCommand
{
    private static readonly JsonSerializerOptions CatalogJson = new(JsonSerializerOptions.Strict)
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    public static async Task<int> ExecuteAsync(IServiceProvider services, string path, CancellationToken cancellationToken)
    {
        if (!services.GetRequiredService<IOptions<ElasticsearchOptions>>().Value.Enabled)
        {
            Console.Error.WriteLine(Messages.Get(LocalizationKeys.CatalogImportDisabled));
            return 1;
        }

        try
        {
            ClothingProduct[] products;
            await using (var file = File.Open(path, new FileStreamOptions
            {
                Mode = FileMode.Open,
                Access = FileAccess.Read,
                Share = FileShare.Read,
                Options = FileOptions.Asynchronous
            }))
            {
                products = await JsonSerializer.DeserializeAsync<ClothingProduct[]>(file, CatalogJson, cancellationToken)
                    ?? throw new JsonException();
            }

            await services.GetRequiredService<ClothingCatalogImporter>().ImportAsync(products, cancellationToken);
            Console.WriteLine(Messages.Get(LocalizationKeys.CatalogImportCompleted));
            return 0;
        }
        catch (Exception exception) when (exception is JsonException or InvalidDataException)
        {
            Console.Error.WriteLine(Messages.Get(LocalizationKeys.CatalogInvalidProducts));
            return 1;
        }
    }
}
