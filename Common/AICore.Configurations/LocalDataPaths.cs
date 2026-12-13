namespace AICore.Configurations;

public sealed class LocalDataPaths
{
    public LocalDataPaths(LocalDataOptions settings)
    {
        var path = settings.RootPath;
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path)
            || (OperatingSystem.IsWindows() && path.StartsWith(@"\\", StringComparison.Ordinal)))
        {
            throw new InvalidDataException("LocalData:RootPath must be an absolute local directory.");
        }

        DirectoryInfo root;
        try
        {
            root = new DirectoryInfo(Path.GetFullPath(path));
        }
        catch (ArgumentException)
        {
            throw new InvalidDataException("LocalData:RootPath contains an invalid directory path.");
        }

        if (!root.Exists)
        {
            throw new InvalidDataException("LocalData:RootPath must be provisioned before starting AICore.");
        }

        for (var directory = root.Parent; directory is not null; directory = directory.Parent)
        {
            LocalDataAccess.EnsureOutsideRepository(directory);
        }

        LocalDataAccess.ValidateDirectory(root.FullName);
        RootPath = root.FullName;
        SecretsDirectory = Path.Combine(RootPath, "Secrets");
        SecretsFile = Path.Combine(SecretsDirectory, "secrets.json");
        ChatGptDirectory = Path.Combine(RootPath, "ChatGPT");
        BenchmarkDirectory = Path.Combine(RootPath, "Benchmark");
    }

    public string RootPath { get; }
    public string SecretsDirectory { get; }
    public string SecretsFile { get; }
    public string ChatGptDirectory { get; }
    public string BenchmarkDirectory { get; }

    public string GetSessionDatabaseFile(SessionDataScope scope) => scope switch
    {
        SessionDataScope.Interactive => Path.Combine(RootPath, "Sessions", "aicore-sessions.sqlite3"),
        SessionDataScope.Benchmark => Path.Combine(BenchmarkDirectory, "Sessions", "aicore-benchmark-sessions.sqlite3"),
        _ => throw new ArgumentOutOfRangeException(nameof(scope))
    };

    public string GetSessionClientKeyFile(SessionDataScope scope) => scope switch
    {
        SessionDataScope.Interactive => Path.Combine(SecretsDirectory, "session-client.key"),
        SessionDataScope.Benchmark => Path.Combine(SecretsDirectory, "benchmark-session-client.key"),
        _ => throw new ArgumentOutOfRangeException(nameof(scope))
    };
}
