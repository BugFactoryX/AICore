namespace IACore.Benchmark.Contracts.DTOs.Results;

public sealed record BenchmarkFailedCasesDto(Guid RunId, int Total, BenchmarkFailedCaseDto[] Cases,
    BenchmarkExtractionMetricsDto? ExtractionMetrics);
