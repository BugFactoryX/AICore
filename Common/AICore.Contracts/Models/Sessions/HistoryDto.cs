namespace AICore.Contracts.Models.Sessions;

public enum HistoryPurpose
{
    Main = 0,
    Module = 1,
    Task = 2,
    ContextSegment = 3,
    BudgetSegment = 4
}

public enum HistoryEntryRole
{
    User = 0,
    Assistant = 1
}

public sealed record HistoryBranchDto(HistoryPurpose Purpose, string? ScopeKey = null);

public sealed record HistorySummaryDto(Guid HistoryId, Guid? ParentHistoryId, Guid? ParentAnchorEntryId,
    HistoryPurpose Purpose, string? ScopeKey, DateTimeOffset UpdatedAtUtc)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ModelRouteDto? LastRoute { get; init; }
}

public sealed record HistoryEntryDto(Guid EntryId, Guid RequestId, long Sequence, HistoryEntryRole Role,
    string Content, DateTimeOffset CreatedAtUtc);

public sealed record HistoryPageDto(HistoryEntryDto[] Items, long? NextCursor);
