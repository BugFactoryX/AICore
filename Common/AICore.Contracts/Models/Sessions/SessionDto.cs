namespace AICore.Contracts.Models.Sessions;

public enum SessionStatus
{
    Active = 0,
    Archived = 1
}

public enum SessionErrorCode
{
    InvalidRequest = 0,
    NotFound = 1,
    Conflict = 2,
    Archived = 3,
    StorageUnavailable = 4,
    ContextLimitExceeded = 5,
    BudgetExceeded = 6,
    ModelUnavailable = 7
}

public sealed record CreateSessionRequestDto(Guid RequestId, string? Title = null);

public sealed record UpdateSessionRequestDto(long ExpectedVersion, string? Title = null, SessionStatus? Status = null);

public sealed record SessionSummaryDto(Guid SessionId, string Title, SessionStatus Status,
    DateTimeOffset CreatedAtUtc, DateTimeOffset UpdatedAtUtc, long Version);

public sealed record SessionDetailDto(SessionSummaryDto Session, Guid MainHistoryId,
    HistorySummaryDto[] Histories, ModelRouteDto[] UsedRoutes);

public sealed record SessionListDto(SessionSummaryDto[] Items, string? NextCursor);

public sealed record SessionErrorDto(SessionErrorCode Code);
