namespace IACore.Benchmark.Contracts.DTOs;

public sealed record BenchmarkRunRequestDto(Guid RequestId, string ProfileId, string? CaseId = null, int Parallelism = 1);
