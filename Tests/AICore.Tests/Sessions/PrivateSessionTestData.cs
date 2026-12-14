namespace AICore.Tests.Sessions;

internal sealed class PrivateSessionTestData : IDisposable
{
    public static DateTimeOffset Now { get; } = new(2026, 1, 1, 10, 0, 0, TimeSpan.Zero);
    public static ModelRouteDto Route { get; } = new("test-module", "test-connection", "test-provider", "test-model");

    private readonly string _parent = Path.GetFullPath(Path.GetTempPath());
    private readonly string _name = $"aicore-session-tests-{Guid.NewGuid():N}";
    private readonly ConfigurationManager _configuration = new();

    public PrivateSessionTestData()
    {
        var root = Path.Combine(_parent, _name);
        if (OperatingSystem.IsWindows())
        {
            using var identity = WindowsIdentity.GetCurrent();
            var user = identity.User ?? throw new InvalidOperationException("The test process has no Windows user.");
            var security = new DirectorySecurity();
            security.SetOwner(user);
            security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
            security.AddAccessRule(new FileSystemAccessRule(user, FileSystemRights.FullControl,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
            new DirectoryInfo(root).Create(security);
        }
        else
        {
            Directory.CreateDirectory(root, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        Paths = new LocalDataPaths(new LocalDataOptions { RootPath = root });
    }

    public LocalDataPaths Paths { get; }

    public ServiceProvider OpenServices(CancellationToken cancellationToken, SessionDataScope scope = SessionDataScope.Interactive,
        SessionBudgetOptions? budget = null, SessionModelOptions[]? models = null, int? contextLimit = null,
        Action<SqliteTransaction, CancellationToken>? commitFinalization = null, int? storageTimeoutSeconds = null)
    {
        var services = new ServiceCollection();
        services.AddSingleton(Paths);
        services.AddSingleton<TimeProvider>(new Clock());
        services.AddSessions(_configuration);
        services.Configure<SessionsOptions>(options =>
        {
            options.Scope = scope;
            options.Budget = budget;
            options.Models = models?.ToList() ?? [];
            options.ContextLimitTokens = contextLimit ?? options.ContextLimitTokens;
            options.StorageTimeoutSeconds = storageTimeoutSeconds ?? options.StorageTimeoutSeconds;
        });
        if (commitFinalization is not null)
        {
            services.AddSingleton<ISessionStore>(provider =>
            {
                var options = provider.GetRequiredService<IOptions<SessionsOptions>>().Value;
                var database = new SessionDatabase(Paths.GetSessionDatabaseFile(options.Scope), options.StorageTimeoutSeconds, commitFinalization);
                return new SqliteSessionStore(Paths, options, database);
            });
        }

        var provider = services.BuildServiceProvider();
        try
        {
            provider.GetRequiredService<ISessionStore>().Initialize(Now, cancellationToken);
            return provider;
        }
        catch
        {
            provider.Dispose();
            throw;
        }
    }

    public string CreateKey(SessionDataScope scope)
    {
        var key = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        WriteKey(scope, key);
        return key;
    }

    public void WriteKey(SessionDataScope scope, string contents)
    {
        var fileOptions = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
        if (OperatingSystem.IsWindows())
        {
            Directory.CreateDirectory(Paths.SecretsDirectory);
        }
        else
        {
            Directory.CreateDirectory(Paths.SecretsDirectory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            fileOptions.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        }

        using var stream = new FileStream(Paths.GetSessionClientKeyFile(scope), fileOptions);
        using var writer = new StreamWriter(stream);
        writer.Write(contents);
    }

    public void Dispose()
    {
        _configuration.Dispose();
        var root = Path.GetFullPath(Paths.RootPath);
        if (!string.Equals(Path.GetRelativePath(_parent, root), _name, StringComparison.Ordinal)
            || File.GetAttributes(root).HasFlag(FileAttributes.ReparsePoint))
        {
            throw new InvalidOperationException("Refusing to delete anything outside the test directory.");
        }

        Directory.Delete(root, recursive: true);
    }

    internal sealed class Clock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => Now;
    }
}
