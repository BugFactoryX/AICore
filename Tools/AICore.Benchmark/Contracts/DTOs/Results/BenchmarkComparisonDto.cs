namespace AICore.Benchmark.Contracts.DTOs.Results;

public sealed record BenchmarkComparisonDto(Guid BaselineRunId, Guid CandidateRunId, string Comparability, string[] Conditions,
    BenchmarkMetricsDto Baseline, BenchmarkMetricsDto Candidate, BenchmarkExtractionMetricsDto? BaselineExtraction,
    BenchmarkExtractionMetricsDto? CandidateExtraction, string[] ImprovedCases, string[] RegressedCases)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public BenchmarkDialogueMetricsDto? BaselineDialogue { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public BenchmarkDialogueMetricsDto? CandidateDialogue { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ActiveModuleDto? BaselineTarget { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ActiveModuleDto? CandidateTarget { get; init; }
}
