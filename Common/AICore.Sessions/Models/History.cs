namespace AICore.Sessions.Models;

public sealed record History(Guid SessionId, HistorySummaryDto Summary);

public sealed record CreateHistory(Guid SessionId, Guid ParentHistoryId, HistoryPurpose Purpose,
    string? ScopeKey = null, Guid? ParentAnchorEntryId = null);
