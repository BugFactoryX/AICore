namespace IACore.Benchmark.Contracts.DTOs.Results;

public sealed record BenchmarkMetricsDto(int LatencySamples, double? MinimumMs, double? MaximumMs, double? AverageMs,
    double? P50Ms, double? P95Ms, double? P99Ms, double? ThroughputPerSecond,
    double? SuccessRate, double? ErrorRate, double? TimeoutRate, double? AnswerAccuracy, double? EvaluationCoverage);
