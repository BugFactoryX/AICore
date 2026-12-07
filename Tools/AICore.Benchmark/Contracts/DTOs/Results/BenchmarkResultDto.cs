namespace AICore.Benchmark.Contracts.DTOs.Results;

public sealed record BenchmarkResultDto(BenchmarkRunStatusDto Status, BenchmarkMetricsDto Metrics);
