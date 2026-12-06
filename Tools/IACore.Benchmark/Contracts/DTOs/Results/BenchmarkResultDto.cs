namespace IACore.Benchmark.Contracts.DTOs.Results;

public sealed record BenchmarkResultDto(BenchmarkRunStatusDto Status, BenchmarkMetricsDto Metrics);
