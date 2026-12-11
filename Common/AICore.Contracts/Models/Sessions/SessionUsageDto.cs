namespace AICore.Contracts.Models.Sessions;

public sealed record ModelTokensDto(long? Input = null, long? Output = null, long? Total = null,
    long? CachedInput = null, long? ReasoningOutput = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] long? CacheWriteInput = null);

public sealed record SessionMoneyDto(string Currency, long AmountMicros);

public sealed record SessionBudgetDto(long? MaxTokens, SessionMoneyDto? CostLimit);

public sealed record SessionUsageDto(Guid SessionId, Guid? HistoryId, ModelTokensDto? ReportedTokens,
    ModelTokensDto? EstimatedTokens, SessionMoneyDto[] EstimatedCosts, long ReportedCallCount,
    long UnreportedCallCount, SessionBudgetDto? Budget = null)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public SessionBudgetDto? BranchBudget { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public long? BudgetedTokens { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public long ReservedCallCount { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public long UncertainCallCount { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public long? ReservedTokens { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public SessionMoneyDto[]? ReservedCosts { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public long? UnpricedCallCount { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public long? RemainingTokens { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public SessionMoneyDto? RemainingCost { get; init; }
}
