namespace AICore.Benchmark.Contracts.DTOs.Execution;

public sealed record BenchmarkRunStatusDto(Guid RunId, string ProfileId, string ScenarioFingerprint, int Parallelism,
    BenchmarkRunState State, ActiveModuleDto? Target, BenchmarkCountsDto Counts, BenchmarkError? Error);
