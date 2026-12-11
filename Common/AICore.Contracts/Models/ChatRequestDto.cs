namespace AICore.Contracts.Models;

public sealed record ChatRequestDto(string Prompt)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ModuleId { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Guid? SessionId { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Guid? HistoryId { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Guid? RequestId { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public HistoryBranchDto? Branch { get; init; }

    [JsonIgnore]
    public bool UsesSession => SessionId.HasValue || HistoryId.HasValue || RequestId.HasValue || Branch is not null;
}
