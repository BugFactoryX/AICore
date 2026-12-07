namespace AICore.Benchmark.Contracts.DTOs;

public sealed record BenchmarkTestCaseDto(string DatasetId, int Version, string DatasetFingerprint, string CaseId, string Prompt,
    string[]? ExpectedIds, BenchmarkExtractionExpectationDto? ExpectedExtraction);
