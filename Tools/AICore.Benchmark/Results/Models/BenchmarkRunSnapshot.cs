namespace AICore.Benchmark.Results.Models;

internal sealed record BenchmarkRunSnapshot(BenchmarkRunRequestDto Request, string Fingerprint, DateTimeOffset CreatedAtUtc,
    int PlannedCases, BenchmarkRunState State, ActiveModuleDto? Target = null, double? MeasuredSeconds = 0,
    BenchmarkError? Error = null, string? EvaluatorRevision = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] BenchmarkPlanDto? Plan = null)
{
    public bool IsActive() => State is BenchmarkRunState.Starting or BenchmarkRunState.Running or BenchmarkRunState.Cancelling;

    public static bool SameTarget(ActiveModuleDto baseline, ActiveModuleDto candidate) =>
        string.Equals(baseline.ModuleId, candidate.ModuleId, StringComparison.OrdinalIgnoreCase)
        && baseline.Provider == candidate.Provider && baseline.ModelId == candidate.ModelId;

    public static bool SameLegacyRevision(ChatRuntimeRevisionDto? baseline, ChatRuntimeRevisionDto? candidate)
    {
        if (baseline == candidate)
        {
            return true;
        }

        const string legacy = ElasticsearchOptions.LegacyClothingIndexName;
        return baseline?.Catalog is { IndexUuid.Length: > 0 } && candidate?.Catalog is not null
            && ((baseline.CatalogIndexName is null && candidate.CatalogIndexName == legacy)
                || (baseline.CatalogIndexName == legacy && candidate.CatalogIndexName is null))
            && (baseline with { CatalogIndexName = candidate.CatalogIndexName }) == candidate;
    }
}
