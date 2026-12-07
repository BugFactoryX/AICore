namespace AICore.API.DependencyInjection;

internal static class ElasticsearchRegistration
{
    private const string NoAuthentication = "None";
    private const string ClothingIndexPrefix = "iacore-";

    public static void Register(IServiceCollection services, IConfiguration configuration, bool importCatalog)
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
        if (importCatalog)
        {
            services.AddSingleton(provider => new ClothingCatalogImporter(provider.GetRequiredService<ElasticsearchClient>(),
                provider.GetRequiredService<IOptions<ElasticsearchOptions>>().Value.Indices.ClothingProducts));
        }
        else
        {
            services.AddSingleton<IClothingProductSearch>(provider =>
            {
                var settings = provider.GetRequiredService<IOptions<ElasticsearchOptions>>().Value;
                return new ClothingProductSearch(provider.GetRequiredService<ElasticsearchClient>(),
                    settings.Indices.ClothingProducts, settings.Enabled, provider.GetRequiredService<ILogger<ClothingProductSearch>>());
            });
        }
    }
}
