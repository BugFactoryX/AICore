namespace AICore.Benchmark.Contracts.DTOs.Results;

public sealed record BenchmarkResultDto(BenchmarkRunStatusDto Status, BenchmarkMetricsDto Metrics)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public BenchmarkDialogueMetricsDto? Dialogue { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public BenchmarkConversationResultDto[]? Conversations { get; init; }
}
