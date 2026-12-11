namespace AICore.Benchmark.Contracts.DTOs;

public sealed record BenchmarkTestCaseDto(string DatasetId, int Version, string DatasetFingerprint, string CaseId, string Prompt,
    string[]? ExpectedIds, BenchmarkExtractionExpectationDto? ExpectedExtraction)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public BenchmarkDialogueTurnDto[]? Turns { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public BenchmarkCatalogDto? Catalog { get; init; }
}
