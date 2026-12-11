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

        var root = new DirectoryInfo(Path.GetFullPath(path));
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
}
