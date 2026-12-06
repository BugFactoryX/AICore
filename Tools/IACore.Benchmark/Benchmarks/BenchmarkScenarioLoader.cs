using System.Security.Cryptography;

namespace IACore.Benchmark.Benchmarks;

internal sealed class BenchmarkScenarioLoader
{
    private const string Profiles = "Profiles";
    private const string Datasets = "Datasets";
    private const int DatasetVersion = 1;
    private const int MaxAssetBytes = 128 * 1024;
    private const int MaxCases = 64;
    private const int MaxRequests = 128;
    private const int MaxPromptLength = 2048;
    private const int MaxExpectedIds = 20;
    private static readonly string Assets = Path.Combine(AppContext.BaseDirectory, "Benchmarks");

    public async Task<BenchmarkProfile[]> ListAsync(CancellationToken cancellationToken)
    {
        var profiles = new List<BenchmarkProfile>();
        try
        {
            foreach (var path in Directory.EnumerateFiles(Path.Combine(Assets, Profiles), "*.json").Order(StringComparer.Ordinal))
            {
                var (profile, _) = await ReadProfileAsync(Path.GetFileNameWithoutExtension(path), cancellationToken);
                profiles.Add(profile);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            throw new BenchmarkRunException(BenchmarkError.InvalidProfile);
        }

        return profiles.ToArray();
    }

    public async Task<BenchmarkScenario> LoadAsync(string profileId, CancellationToken cancellationToken)
    {
        var (profile, profileBytes) = await ReadProfileAsync(profileId, cancellationToken);
        var datasetBytes = await ReadAssetAsync(Datasets, profile.DatasetId, cancellationToken);
        try
        {
            var dataset = JsonSerializer.Deserialize<BenchmarkDataset>(datasetBytes, JsonSerializerOptions.Strict);
            if (dataset is not { Version: DatasetVersion, Cases.Length: > 0 and <= MaxCases }
                || dataset.Cases.Length * profile.Repetitions + profile.WarmupRequests > MaxRequests)
            {
                throw new JsonException();
            }

            var caseIds = new HashSet<string>(StringComparer.Ordinal);
            foreach (var testCase in dataset.Cases)
            {
                if (testCase is null || string.IsNullOrWhiteSpace(testCase.Id) || testCase.Id.Length > BenchmarkLimits.MaxCaseIdLength
                    || !testCase.Id.All(character => char.IsAsciiLetterOrDigit(character) || character == '-')
                    || !caseIds.Add(testCase.Id) || string.IsNullOrWhiteSpace(testCase.Prompt) || testCase.Prompt.Length > MaxPromptLength
                    || testCase.ExpectedIds is null || testCase.ExpectedIds.Length > MaxExpectedIds
                    || testCase.ExpectedIds.Any(string.IsNullOrWhiteSpace)
                    || testCase.ExpectedIds.ToHashSet(StringComparer.OrdinalIgnoreCase).Count != testCase.ExpectedIds.Length)
                {
                    throw new JsonException();
                }
            }

            var fingerprint = $"{Convert.ToHexString(SHA256.HashData(profileBytes))}:{Convert.ToHexString(SHA256.HashData(datasetBytes))}";
            return new BenchmarkScenario(profile, dataset.Cases, fingerprint);
        }
        catch (JsonException)
        {
            throw new BenchmarkRunException(BenchmarkError.InvalidProfile);
        }
    }

    private static async Task<(BenchmarkProfile Profile, byte[] Bytes)> ReadProfileAsync(string profileId, CancellationToken cancellationToken)
    {
        var bytes = await ReadAssetAsync(Profiles, profileId, cancellationToken);
        try
        {
            using var json = JsonDocument.Parse(bytes, new JsonDocumentOptions { AllowDuplicateProperties = false });
            if (json.RootElement.ValueKind != JsonValueKind.Object || json.RootElement.GetPropertyCount() != 1
                || !json.RootElement.TryGetProperty(BenchmarkProfile.SectionName, out var section))
            {
                throw new JsonException();
            }

            var profile = section.Deserialize<BenchmarkProfile>(JsonSerializerOptions.Strict);
            if (profile is not
                {
                    MaxParallelism: >= 1 and <= BenchmarkLimits.MaxParallelism,
                    WarmupRequests: >= 0 and <= 4, Repetitions: >= 1 and <= 10,
                    ConnectionTimeoutSeconds: >= 1 and <= 30, CaseTimeoutSeconds: >= 1 and <= 300, RunTimeoutSeconds: <= 3600
                } || profile.Id != profileId || string.IsNullOrWhiteSpace(profile.ModuleId)
                || !IsAssetId(profile.DatasetId) || profile.RunTimeoutSeconds < profile.CaseTimeoutSeconds)
            {
                throw new JsonException();
            }

            return (profile, bytes);
        }
        catch (JsonException)
        {
            throw new BenchmarkRunException(BenchmarkError.InvalidProfile);
        }
    }

    private static async Task<byte[]> ReadAssetAsync(string subdirectory, string id, CancellationToken cancellationToken)
    {
        if (!IsAssetId(id))
        {
            throw new BenchmarkRunException(BenchmarkError.InvalidProfile);
        }

        var directory = Path.Combine(Assets, subdirectory);
        var path = Path.Combine(directory, id + ".json");
        try
        {
            if (File.GetAttributes(Assets).HasFlag(FileAttributes.ReparsePoint)
                || File.GetAttributes(directory).HasFlag(FileAttributes.ReparsePoint)
                || File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
            {
                throw new BenchmarkRunException(BenchmarkError.InvalidProfile);
            }

            await using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, FileOptions.Asynchronous);
            if (file.Length is <= 0 or > MaxAssetBytes)
            {
                throw new BenchmarkRunException(BenchmarkError.InvalidProfile);
            }

            var bytes = new byte[file.Length];
            await file.ReadExactlyAsync(bytes, cancellationToken);
            return bytes;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            throw new BenchmarkRunException(BenchmarkError.InvalidProfile);
        }
    }

    private static bool IsAssetId(string id) =>
        !string.IsNullOrEmpty(id) && char.IsAsciiLetterOrDigit(id[0])
        && id.All(character => char.IsAsciiLetterOrDigit(character) || character is '.' or '-');
}
