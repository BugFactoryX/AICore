namespace AICore.Benchmark.Benchmarks;

internal sealed class BenchmarkScenarioLoader
{
    private const string Profiles = "Profiles";
    private const string Datasets = "Datasets";
    private const int LegacyVersion = 1;
    private const int DialogueVersion = 2;
    private const int MaxAssetBytes = 128 * 1024;
    private const int MaxCases = 64;
    private const int MaxRequests = 128;
    private const int MaxPromptLength = 2048;
    private const int MaxExpectedIds = 20;
    private static readonly string Assets = Path.Combine(AppContext.BaseDirectory, "Benchmarks");
    private static readonly JsonSerializerOptions FixtureJson = new(JsonSerializerOptions.Strict)
    {
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase, allowIntegerValues: false) }
    };

    public async Task<BenchmarkOptions[]> ListAsync(CancellationToken cancellationToken)
    {
        var profiles = new List<BenchmarkOptions>();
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
        var (dataset, datasetBytes) = await ReadDatasetAsync(profile.DatasetId, cancellationToken);
        var warmupTurns = Enumerable.Range(0, profile.WarmupRequests).Sum(index => CountTurns(dataset.Cases[index % dataset.Cases.Length]));
        if (dataset.Cases.Sum(CountTurns) * profile.Repetitions + warmupTurns > MaxRequests)
        {
            throw new BenchmarkRunException(BenchmarkError.InvalidProfile);
        }

        return new BenchmarkScenario(profile, dataset.Cases, $"{Fingerprint(profileBytes)}:{Fingerprint(datasetBytes)}", dataset.Catalog);
    }

    public async Task<BenchmarkTestCaseDto> GetTestCaseAsync(string datasetId, string caseId, string? datasetFingerprint,
        CancellationToken cancellationToken)
    {
        var (dataset, bytes) = await ReadDatasetAsync(datasetId, cancellationToken);
        var fingerprint = Fingerprint(bytes);
        if (datasetFingerprint is not null && datasetFingerprint != fingerprint)
        {
            throw new BenchmarkRunException(BenchmarkError.IncompatibleRun);
        }

        var testCase = dataset.Cases.FirstOrDefault(item => item.Id == caseId)
            ?? throw new BenchmarkRunException(BenchmarkError.InvalidRequest);
        return new BenchmarkTestCaseDto(datasetId, dataset.Version, fingerprint, caseId, testCase.Turns?[0].Prompt ?? testCase.Prompt,
            testCase.ExpectedIds, testCase.ExpectedExtraction)
        { Turns = testCase.Turns, Catalog = dataset.Catalog };
    }

    private static async Task<(BenchmarkDataset Dataset, byte[] Bytes)> ReadDatasetAsync(string datasetId,
        CancellationToken cancellationToken)
    {
        var bytes = await ReadAssetAsync(Datasets, datasetId, cancellationToken);
        try
        {
            var dataset = JsonSerializer.Deserialize<BenchmarkDataset>(bytes, FixtureJson);
            if (dataset is not { Version: LegacyVersion or DialogueVersion, Cases.Length: > 0 and <= MaxCases }
                || dataset.Version == LegacyVersion && dataset.Catalog is not null
                || dataset.Version == DialogueVersion && !IsValidCatalog(dataset.Catalog))
            {
                throw new JsonException();
            }

            var caseIds = new List<string>(dataset.Cases.Length);
            var structured = dataset.Cases[0]?.ExpectedExtraction is not null;
            foreach (var testCase in dataset.Cases)
            {
                if (testCase is null || string.IsNullOrWhiteSpace(testCase.Id) || testCase.Id.Length > BenchmarkLimits.MaxCaseIdLength
                    || !testCase.Id.All(character => char.IsAsciiLetterOrDigit(character) || character == '-')
                    || caseIds.Contains(testCase.Id, StringComparer.Ordinal)
                    || (dataset.Version == LegacyVersion ? !ValidLegacyCase(testCase, structured) : !ValidDialogueCase(testCase)))
                {
                    throw new JsonException();
                }

                caseIds.Add(testCase.Id);
            }

            return (dataset, bytes);
        }
        catch (JsonException)
        {
            throw new BenchmarkRunException(BenchmarkError.InvalidProfile);
        }
    }

    private static bool ValidLegacyCase(BenchmarkCase testCase, bool structured) =>
        testCase.Turns is null && ValidPrompt(testCase.Prompt) && HasLegacyExpectation(testCase, structured);

    private static bool HasLegacyExpectation(BenchmarkCase testCase, bool structured) => testCase switch
    {
        { ExpectedIds: null, ExpectedExtraction: { } extraction } when structured =>
            StructuredExtractionEvaluator.IsValidExpectation(extraction),
        { ExpectedIds: { Length: <= MaxExpectedIds } ids, ExpectedExtraction: null } when !structured =>
            ids.All(id => !string.IsNullOrWhiteSpace(id)) && ids.Distinct(StringComparer.OrdinalIgnoreCase).Count() == ids.Length,
        _ => false
    };

    private static bool ValidDialogueCase(BenchmarkCase testCase) => testCase is
    { Prompt: "", ExpectedIds: null, ExpectedExtraction: null, Turns: { Length: 1 or >= 3 and <= BenchmarkLimits.MaxDialogueTurns } turns }
        && turns[0] is { IsPageRequest: false, Reopen: false, History: BenchmarkHistoryAction.Continue }
        && turns.All(turn => turn is not null && ValidPrompt(turn.Prompt) && Enum.IsDefined(turn.History) && ValidExpectation(turn.Expected)
            && (!turn.IsPageRequest || turn.Expected.Intent is BenchmarkSearchIntent.Search or BenchmarkSearchIntent.PageUnavailable));

    private static bool ValidExpectation(BenchmarkSearchExpectationDto? expected)
    {
        if (expected is not { } value || !Enum.IsDefined(value.Intent))
        {
            return false;
        }

        if (value.Intent != BenchmarkSearchIntent.Search)
        {
            return value is { Criteria: null, Products: null, Total: null, Offset: 0 };
        }

        return value is
        {
            Criteria: { Conditions.Length: <= MaxExpectedIds } criteria, Products: { Length: <= BenchmarkLimits.MaxResultPageSize } products,
            Total: >= 0 and <= MaxRequests, Offset: >= 0
        } && Enum.IsDefined(criteria.Sort)
            && criteria.Conditions.All(condition => condition is not null && Enum.IsDefined(condition.Field) && Enum.IsDefined(condition.Kind)
                && Enum.IsDefined(condition.Match) && (condition.Values is null || condition.Values.All(ValidPrompt)))
            && criteria.Conditions.Select(condition => (condition.Field, condition.Kind)).Distinct().Count() == criteria.Conditions.Length
            && value.Offset % BenchmarkLimits.MaxResultPageSize == 0
            && products.Length == Math.Min(BenchmarkLimits.MaxResultPageSize, Math.Max(0, value.Total.Value - value.Offset))
            && products.All(product => product is not null && IsAssetId(product.Id) && product.Skus is { Length: > 0 and <= MaxRequests }
                && product.Skus.All(IsAssetId) && product.Skus.Distinct(StringComparer.Ordinal).Count() == product.Skus.Length)
            && products.Select(product => product.Id).Distinct(StringComparer.Ordinal).Count() == products.Length;
    }

    private static bool IsValidCatalog(BenchmarkCatalogDto? catalog) => catalog is
    { IndexName: ElasticsearchOptions.BenchmarkClothingIndexName, MaximumSequenceNumber: >= 0, SeedFingerprint.Length: BenchmarkLimits.Sha256HexLength }
        && catalog.SeedFingerprint.All(char.IsAsciiHexDigit);

    private static bool ValidPrompt(string? prompt) => !string.IsNullOrWhiteSpace(prompt) && prompt.Length <= MaxPromptLength;

    private static int CountTurns(BenchmarkCase item) => item.Turns?.Length ?? 1;

    private static string Fingerprint(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));

    private static async Task<(BenchmarkOptions Profile, byte[] Bytes)> ReadProfileAsync(string profileId, CancellationToken cancellationToken)
    {
        var bytes = await ReadAssetAsync(Profiles, profileId, cancellationToken);
        try
        {
            using var json = JsonDocument.Parse(bytes, new JsonDocumentOptions { AllowDuplicateProperties = false });
            if (json.RootElement.ValueKind != JsonValueKind.Object || json.RootElement.GetPropertyCount() != 1
                || !json.RootElement.TryGetProperty(BenchmarkOptions.SectionName, out var section))
            {
                throw new JsonException();
            }

            var profile = section.Deserialize<BenchmarkOptions>(JsonSerializerOptions.Strict);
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
