namespace AICore.Sessions.Usage;

public enum ModelCallStatus
{
    Recorded = 0,
    Uncertain = 1,
    Reserved = 2,
    NotDispatched = 3
}

public sealed record ModelCall(Guid CallId, Guid SessionId, Guid RequestId, ModelCallStatus Status,
    ModelTokensDto? ReportedTokens = null, ModelTokensDto? EstimatedTokens = null,
    SessionMoneyDto? EstimatedCost = null, string? PricingRevision = null, long? DurationMilliseconds = null,
    string? ReportedModelId = null);

public sealed record ModelCallReservation(ModelCall WithContext, ModelCall FreshBranch,
    SessionBudgetDto? SessionBudget, SessionBudgetDto? BranchBudget);

public sealed record ReservedModelCall(ModelCall Call, Guid HistoryId);
