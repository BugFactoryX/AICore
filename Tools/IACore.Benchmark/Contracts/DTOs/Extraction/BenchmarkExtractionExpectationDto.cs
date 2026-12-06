namespace IACore.Benchmark.Contracts.DTOs.Extraction;

public sealed record BenchmarkExtractionExpectationDto(ExtractionConditionDto[] Conditions, string[] MatchedIds);
