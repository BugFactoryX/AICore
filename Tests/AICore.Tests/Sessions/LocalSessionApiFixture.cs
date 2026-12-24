namespace AICore.Tests.Sessions;

internal sealed class LocalSessionApiFixture : IAsyncDisposable
{
    private readonly PrivateSessionTestData data = new();
    private WebApplication? app;

    public LocalSessionApiFixture(SessionDataScope keyScope = SessionDataScope.Interactive)
    {
        Key = data.CreateKey(keyScope);
    }

    public string Key { get; }
    public LocalDataPaths Paths => data.Paths;
    public Uri Address => new((app ?? throw new InvalidOperationException("The console fixture is stopped.")).Urls.Single());
    public SessionService Sessions => (app ?? throw new InvalidOperationException("The console fixture is stopped."))
        .Services.GetRequiredService<SessionService>();

    public async Task StartAsync(CancellationToken cancellationToken, SyntheticChat.Provider? provider = null,
        SessionBudgetOptions? budget = null, SessionDataScope scope = SessionDataScope.Interactive,
        Func<IServiceProvider, IChatModule>? createModule = null, SessionModelOptions? model = null, int port = 0)
    {
        var client = provider ?? new SyntheticChat.Provider();
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(server => server.Listen(IPAddress.Loopback, port));
        builder.Services.AddSingleton(data.Paths);
        builder.Services.AddSessions(builder.Configuration);
        builder.Services.Configure<SessionsOptions>(options =>
        {
            options.Enabled = true;
            options.Scope = scope;
            options.Models = [model ?? SyntheticChat.Model()];
            options.Budget = budget;
        });
        SessionAccessRegistration.Register(builder.Services);
        builder.Services.AddSingleton<LlmCallExecutor>();
        builder.Services.AddSingleton<IReadOnlyList<IChatModule>>(services =>
            [createModule?.Invoke(services) ?? new SyntheticChat.Module(services.GetRequiredService<LlmCallExecutor>(), client)]);
        builder.Services.AddSingleton<PromptOrchestrator>();
        builder.Services.AddSignalR();
        builder.Services.AddControllers().AddApplicationPart(typeof(SessionsController).Assembly);
        app = builder.Build();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapHub<ChatHub>(ApiEndpoints.ChatHub);
        app.MapControllers();
        await app.StartAsync(cancellationToken);
    }

    public void ReuseInteractiveKeyForBenchmark() => data.WriteKey(SessionDataScope.Benchmark, Key);

    public ConfigurationManager CreateSettings(string culture)
    {
        var settings = new ConfigurationManager();
        settings.AddInMemoryCollection(new Dictionary<string, string?>
        {
            [$"{ApiOptions.SectionName}:BaseUrl"] = Address.AbsoluteUri,
            [$"{LocalizationOptions.SectionName}:DefaultCulture"] = culture,
            [$"{LocalDataOptions.SectionName}:RootPath"] = data.Paths.RootPath
        });
        return settings;
    }

    public async Task StopAsync()
    {
        if (app is { } current)
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await current.StopAsync(timeout.Token);
            await current.DisposeAsync();
            app = null;
        }
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync();
        data.Dispose();
    }
}
