namespace AICore.Benchmark.Contracts.DTOs.Results;

public sealed record BenchmarkFailedCaseDto(string CaseId, int Repetition, string Outcome, string Score,
    BenchmarkExtractionResultDto? Extraction)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public BenchmarkTurnResultDto[]? Turns { get; init; }
}
