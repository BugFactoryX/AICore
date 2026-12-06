namespace IACore.Benchmark.Contracts.DTOs.Results;

public sealed record BenchmarkComparisonDto(Guid BaselineRunId, Guid CandidateRunId, string Comparability, string[] Conditions,
    BenchmarkMetricsDto Baseline, BenchmarkMetricsDto Candidate, BenchmarkExtractionMetricsDto? BaselineExtraction,
    BenchmarkExtractionMetricsDto? CandidateExtraction, string[] ImprovedCases, string[] RegressedCases);
