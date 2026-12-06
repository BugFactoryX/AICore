namespace IACore.Benchmark.Contracts.DTOs.Extraction;

public sealed record BenchmarkExtractionResultDto(bool StructuredExact, bool MatchesCorrect, BenchmarkFieldComparisonDto[] Fields,
    string[] ExpectedMatches, string[] ActualMatches, ExtractionIssueDto[] Issues);
