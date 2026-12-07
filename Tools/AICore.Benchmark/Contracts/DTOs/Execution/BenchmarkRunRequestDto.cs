namespace AICore.Benchmark.Contracts.DTOs.Execution;

public sealed record BenchmarkRunRequestDto(Guid RequestId, string ProfileId, string? CaseId = null, int Parallelism = 1);
