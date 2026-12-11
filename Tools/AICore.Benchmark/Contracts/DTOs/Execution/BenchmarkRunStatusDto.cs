namespace AICore.Benchmark.Contracts.DTOs.Execution;

public sealed record BenchmarkRunStatusDto(Guid RunId, string ProfileId, string ScenarioFingerprint, int Parallelism,
    BenchmarkRunState State, ActiveModuleDto? Target, BenchmarkCountsDto Counts, BenchmarkError? Error)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public BenchmarkPlanDto? Plan { get; init; }
}

public sealed record BenchmarkPlanDto(BenchmarkCatalogDto Catalog, string EvaluatorRevision, int MeasuredTurns, int MeasuredModelCalls,
    int WarmupTurns, int WarmupModelCalls, int Repetitions);
