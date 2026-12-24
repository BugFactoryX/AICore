namespace AICore.API.DependencyInjection;

internal static class ElasticsearchRegistration
{
    private const string ApiKeySetting = "ApiKey";
    private const string CatalogSeedKeysSetting = "CatalogSeedKeys";
    private const int SharedElasticsearchPort = 9200;
    private const int ApprovedCatalogPort = 9201;
    private const int ClusterUuidLength = 22;
    private const int Sha256HexLength = 64;
    private const string AICoreClusterPrefix = "aicore-";
    private const string ApprovedCatalogCluster = "aicore-cluster";

    public static void Register(IServiceCollection services, IConfiguration configuration,
        CatalogSeedProfile? catalog = null, bool prepare = false)
    {
        var section = configuration.GetSection(ElasticsearchOptions.SectionName);
        services.AddOptions<ElasticsearchOptions>()
            .Bind(section, options => options.ErrorOnUnknownConfiguration = true)
            .PostConfigure(settings =>
            {
                if (catalog is { } selected)
                {
                    var search = prepare ? CatalogSeedProfile.Legacy : selected;
                    var seed = prepare ? selected : CatalogSeedProfile.Disabled;
                    if ((section[nameof(ElasticsearchOptions.CatalogSearchProfile)] is not null && settings.CatalogSearchProfile != search)
                        || (section[nameof(ElasticsearchOptions.CatalogSeedProfile)] is not null && settings.CatalogSeedProfile != seed))
                    {
                        throw new OptionsValidationException(Options.DefaultName, typeof(ElasticsearchOptions),
                            ["The selected catalog conflicts with the legacy Elasticsearch profile settings."]);
                    }

                    settings.CatalogSearchProfile = search;
                    settings.CatalogSeedProfile = seed;
                }
            })
            .Validate(settings => catalog is null || settings.Enabled, "The selected catalog requires Elasticsearch to be enabled.")
            .Validate(settings => settings.Endpoint is
            {
                IsAbsoluteUri: true, IsLoopback: true, Scheme: "http" or "https", Port: > 0,
                AbsolutePath: "/", UserInfo: "", Query: "", Fragment: ""
            } endpoint
                && (endpoint.IdnHost == "localhost" || endpoint.HostNameType is UriHostNameType.IPv4 or UriHostNameType.IPv6),
                "Elasticsearch:Endpoint must be a loopback HTTP(S) address without credentials or a path.")
            .Validate(settings => !settings.Enabled || IsLocalDevelopment(settings)
                || (settings.Endpoint is { Scheme: "https", Port: not SharedElasticsearchPort }
                    && settings.AuthenticationType is "" or ApiKeySetting
                    && settings.CertificateSha256 is { Length: Sha256HexLength } pin && pin.All(char.IsAsciiHexDigit)),
                "Protected Elasticsearch requires dedicated loopback HTTPS, an index-scoped API key and a SHA-256 fingerprint.")
            .Validate(settings => !settings.Enabled || !IsLocalDevelopment(settings)
                || (settings is
                {
                    ClusterName: "", ClusterUuid: "", CertificateSha256: "", AuthenticationType: "",
                    CatalogSearchProfile: CatalogSeedProfile.Legacy, CatalogSeedProfile: CatalogSeedProfile.Legacy or CatalogSeedProfile.Disabled
                }),
                "Loopback HTTP supports only the local Legacy catalog without protected connection settings.")
            .Validate(settings => settings.RequestTimeoutSeconds is > 0 and <= int.MaxValue / 1000,
                "Elasticsearch:RequestTimeoutSeconds must be positive and within the HTTP client limit.")
            .Validate(settings => settings.Indices is null || settings.Indices.ClothingProducts == SeedGenerator.ClothingIndexName,
                $"Elasticsearch:Indices:ClothingProducts must be {SeedGenerator.ClothingIndexName}.")
            .Validate(settings => Enum.IsDefined(settings.CatalogSeedProfile), "Elasticsearch:CatalogSeedProfile is invalid.")
            .Validate(settings => settings.CatalogSearchProfile is CatalogSeedProfile.Legacy or CatalogSeedProfile.Development or CatalogSeedProfile.Benchmark,
                "Elasticsearch:CatalogSearchProfile is invalid.")
            .Validate(settings => !settings.Enabled || settings.CatalogSearchProfile == CatalogSeedProfile.Legacy
                || settings.CatalogSeedProfile == CatalogSeedProfile.Disabled || settings.CatalogSeedProfile == settings.CatalogSearchProfile,
                "Advanced search requires a disabled seed or a seed of the same catalog profile.")
            .Validate(settings => !settings.Enabled || (settings.CatalogSearchProfile == CatalogSeedProfile.Legacy
                && settings.CatalogSeedProfile is CatalogSeedProfile.Legacy or CatalogSeedProfile.Disabled)
                || (settings.ClusterName == ApprovedCatalogCluster && settings.Endpoint is { Port: ApprovedCatalogPort } endpoint
                    && endpoint.Host == IPAddress.Loopback.ToString()),
                "The advanced catalog profiles require the approved AICore cluster at https://127.0.0.1:9201.")
            .Validate(settings => !settings.Enabled || IsLocalDevelopment(settings) || (settings.ClusterName is { } name && name.Length > AICoreClusterPrefix.Length
                && name.StartsWith(AICoreClusterPrefix, StringComparison.Ordinal)
                && settings.ClusterUuid is { Length: ClusterUuidLength } uuid
                && uuid.All(character => char.IsAsciiLetterOrDigit(character) || character is '-' or '_')),
                "Elasticsearch requires a dedicated AICore cluster name and a pinned cluster UUID.")
            .ValidateOnStart();
        services.AddSingleton(_ => new HttpRequestInvoker(DisableRedirects));
        services.AddSingleton(provider =>
        {
            var settings = provider.GetRequiredService<IOptions<ElasticsearchOptions>>().Value;
            var endpoint = settings.Endpoint ?? throw new InvalidOperationException("The Elasticsearch endpoint is missing.");
            if (IsLocalDevelopment(settings) && endpoint.IdnHost == "localhost")
            {
                endpoint = new UriBuilder(endpoint) { Host = IPAddress.Loopback.ToString() }.Uri;
            }

            var invoker = provider.GetRequiredService<HttpRequestInvoker>();
            var clientSettings = new ElasticsearchClientSettings(new SingleNodePool(endpoint), invoker)
                .DisableAutomaticProxyDetection(true)
                .MaximumRetries(0)
                .RequestTimeout(TimeSpan.FromSeconds(settings.RequestTimeoutSeconds));
            if (settings.Enabled && !IsLocalDevelopment(settings))
            {
                var credentialProfile = settings.CatalogSearchProfile == CatalogSeedProfile.Legacy
                    ? settings.CatalogSeedProfile : settings.CatalogSearchProfile;
                var apiKey = ReadApiKey(provider.GetRequiredService<LocalDataPaths>(), credentialProfile);
                clientSettings.Authentication(new ApiKey(apiKey))
                    .ServerCertificateValidationCallback((_, certificate, _, errors) =>
                        ValidateCertificate(certificate, errors, settings.CertificateSha256));
            }

            return new ElasticsearchClient(clientSettings);
        });
        services.AddSingleton<IClothingProductSearch>(provider =>
        {
            var settings = provider.GetRequiredService<IOptions<ElasticsearchOptions>>().Value;
            var searchIndex = SeedGenerator.IndexFor(settings.CatalogSearchProfile)
                ?? throw new InvalidOperationException("The selected clothing search profile has no concrete index.");
            var local = IsLocalDevelopment(settings);
            return new ClothingProductSearch(provider.GetRequiredService<ElasticsearchClient>(),
                searchIndex, local ? null : settings.ClusterName, local ? null : settings.ClusterUuid, settings.Enabled,
                provider.GetRequiredService<ILogger<ClothingProductSearch>>(), settings.CatalogSearchProfile != CatalogSeedProfile.Legacy);
        });
        services.AddSingleton<ISeedGenerator>(provider =>
        {
            var settings = provider.GetRequiredService<IOptions<ElasticsearchOptions>>().Value;
            var paths = provider.GetRequiredService<LocalDataPaths>();
            var seedIndex = SeedGenerator.IndexFor(settings.CatalogSeedProfile) ?? SeedGenerator.ClothingIndexName;
            var local = IsLocalDevelopment(settings);
            return new SeedGenerator(provider.GetRequiredService<ElasticsearchClient>(), seedIndex,
                local ? null : settings.ClusterName, local ? null : settings.ClusterUuid, settings.Enabled, Path.Combine(paths.RootPath, "elasticsearch-seed.lock"),
                provider.GetRequiredService<ILogger<SeedGenerator>>(), settings.CatalogSeedProfile);
        });
        services.AddHostedService<SeedDataHostedService>();
    }

    private static bool IsLocalDevelopment(ElasticsearchOptions settings) => settings.Endpoint?.Scheme == Uri.UriSchemeHttp;

    private static string ReadApiKey(LocalDataPaths paths, CatalogSeedProfile profile)
    {
        LocalDataAccess.ValidateDirectory(paths.SecretsDirectory);
        LocalDataAccess.ValidateFile(paths.SecretsFile);
        using var secrets = new ConfigurationManager();
        secrets.AddJsonFile(paths.SecretsFile, optional: true, reloadOnChange: false);
        var keyPath = profile is CatalogSeedProfile.Development or CatalogSeedProfile.Benchmark
            ? ConfigurationPath.Combine(ElasticsearchOptions.SectionName, CatalogSeedKeysSetting, profile.ToString())
            : ConfigurationPath.Combine(ElasticsearchOptions.SectionName, ApiKeySetting);
        var apiKey = secrets[keyPath];
        return apiKey is { Length: > 0 } && apiKey.All(character => char.IsAsciiLetterOrDigit(character) || character is '+' or '/' or '=')
            ? apiKey : throw new InvalidDataException("A valid local Elasticsearch API key is required for the selected catalog profile.");
    }

    private static bool ValidateCertificate(X509Certificate? certificate, SslPolicyErrors errors, string fingerprint)
    {
        if (certificate is not X509Certificate2 leaf
            || (errors & ~SslPolicyErrors.RemoteCertificateChainErrors) != SslPolicyErrors.None
            || !string.Equals(leaf.GetCertHashString(HashAlgorithmName.SHA256), fingerprint, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        using var trust = new X509Chain();
        trust.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
        trust.ChainPolicy.CustomTrustStore.Add(leaf);
        trust.ChainPolicy.ApplicationPolicy.Add(new Oid("1.3.6.1.5.5.7.3.1"));
        trust.ChainPolicy.DisableCertificateDownloads = true;
        trust.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
        return trust.Build(leaf);
    }

    private static HttpMessageHandler DisableRedirects(HttpMessageHandler handler, BoundConfiguration _)
    {
        switch (handler)
        {
            case SocketsHttpHandler sockets:
                sockets.AllowAutoRedirect = false;
                break;
            case HttpClientHandler client:
                client.AllowAutoRedirect = false;
                break;
            default:
                throw new InvalidOperationException("AICore Elasticsearch requires an HTTP handler with redirect control.");
        }

        return handler;
    }
}
