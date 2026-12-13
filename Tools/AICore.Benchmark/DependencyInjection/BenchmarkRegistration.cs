namespace AICore.Benchmark.DependencyInjection;

public static class BenchmarkRegistration
{
    private static readonly TimeSpan ShutdownTimeout = TimeSpan.FromSeconds(20);

    public static void AddBenchmark(this IServiceCollection services) => AddBenchmark(services, AppSettings.Load());

    internal static void AddBenchmark(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<ApiOptions>()
            .Bind(configuration.GetRequiredSection(ApiOptions.SectionName), options => options.ErrorOnUnknownConfiguration = true)
            .Validate(settings => settings.HasLoopbackHttpAddress(), "Benchmark target must be an absolute loopback HTTP address.")
            .ValidateOnStart();
        services.AddOptions<LocalDataOptions>()
            .Bind(configuration.GetRequiredSection(LocalDataOptions.SectionName), options => options.ErrorOnUnknownConfiguration = true)
            .ValidateOnStart();
        // Fixture discovery has no local storage dependency. A failed provision check can be retried.
        services.AddSingleton(provider => new Lazy<LocalDataPaths>(
            () => new LocalDataPaths(provider.GetRequiredService<IOptions<LocalDataOptions>>().Value), LazyThreadSafetyMode.PublicationOnly));

        services.AddHttpClient(BenchmarkApiClient.HttpClientName, (provider, client) =>
            {
                client.BaseAddress = provider.GetRequiredService<IOptionsMonitor<ApiOptions>>().CurrentValue.BaseUrl;
                // The profile owns per-operation deadlines for this client.
                client.Timeout = Timeout.InfiniteTimeSpan;
                client.MaxResponseContentBufferSize = BenchmarkApiClient.MaxMetadataBytes;
            })
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false, UseProxy = false })
            .RemoveAllLoggers();

        services.Configure<HostOptions>(options => options.ShutdownTimeout = ShutdownTimeout);
        services.AddSingleton<BenchmarkApiClient>();
        services.AddSingleton<BenchmarkResultStore>();
        services.AddSingleton<BenchmarkScenarioLoader>();
        services.AddSingleton<IBenchmarkEvaluator, ClothingSearchEvaluator>();
        services.AddSingleton<BenchmarkRunner>();
        services.AddSingleton(provider => new BenchmarkRunService(provider.GetRequiredService<BenchmarkScenarioLoader>(),
            provider.GetRequiredService<BenchmarkResultStore>(), provider.GetRequiredService<BenchmarkApiClient>(),
            provider.GetRequiredService<BenchmarkRunner>(), provider.GetRequiredService<ILogger<BenchmarkRunService>>()));
        services.AddHostedService(provider => provider.GetRequiredService<BenchmarkRunService>());
    }
}
