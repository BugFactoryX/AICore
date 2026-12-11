namespace AICore.Contracts.Models.Sessions;

public enum ChatTurnStatus
{
    Pending = 0,
    Completed = 1,
    Rejected = 2,
    Failed = 3,
    Cancelled = 4,
    Interrupted = 5
}

public sealed record ModelRouteDto(string ModuleId, string ConnectionId, string Provider, string ModelId);

public sealed record ChatTurnReceiptDto(Guid SessionId, Guid HistoryId, Guid RequestId, ChatTurnStatus Status,
    ModelRouteDto Route, DateTimeOffset StartedAtUtc, DateTimeOffset? FinishedAtUtc);

public sealed record ChatTurnDetailDto(ChatTurnReceiptDto Receipt, ChatResponseDto? Response)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public long? ReportedInputTokens { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public long? EstimatedInputTokens { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public SessionUsageDto? Usage { get; init; }
}
