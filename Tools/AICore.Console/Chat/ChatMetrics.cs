namespace AICore.Console.Chat;

internal static class ChatMetrics
{
    private const decimal MicrosPerUnit = 1_000_000m;

    public static IEnumerable<string> Usage(string heading, SessionUsageDto? usage, bool branch)
    {
        yield return heading;
        var reported = usage?.ReportedTokens;
        yield return Messages.Get(LocalizationKeys.ChatReportedTokens, Count(reported?.Input), Count(reported?.Output),
            Count(reported?.CachedInput), Count(reported?.ReasoningOutput));
        yield return Messages.Get(LocalizationKeys.ChatEstimatedCost, Costs(usage?.EstimatedCosts, emptyMeansNone: false));
        var budget = branch ? usage?.BranchBudget : usage?.Budget;
        var noLimit = Messages.Get(usage is null ? LocalizationKeys.ChatUnknown : LocalizationKeys.ChatNoLimit);
        yield return Messages.Get(LocalizationKeys.ChatLocalBudget, budget?.MaxTokens is { } tokens ? Count(tokens) : noLimit,
            budget?.CostLimit is { } money ? Money(money) : noLimit);
        yield return Messages.Get(LocalizationKeys.ChatReserved, Count(usage?.ReservedTokens), Costs(usage?.ReservedCosts, emptyMeansNone: true));
        yield return Messages.Get(LocalizationKeys.ChatRemaining, budget?.MaxTokens is null ? noLimit : Count(usage?.RemainingTokens),
            budget?.CostLimit is null ? noLimit : Money(usage?.RemainingCost));
        yield return Messages.Get(LocalizationKeys.ChatUsageCoverage, Count(usage?.BudgetedTokens), Count(usage?.UnreportedCallCount),
            Count(usage?.UncertainCallCount), Count(usage?.UnpricedCallCount));
    }

    public static IEnumerable<string> Context(ChatTurnDetailDto? turn, ChatRuntimeRevisionDto? advertised)
    {
        var window = turn?.Response?.RuntimeRevision?.ContextWindowTokens ?? advertised?.ContextWindowTokens;
        yield return Messages.Get(LocalizationKeys.ChatContextWindow, Count(window));
        var reported = turn?.ReportedInputTokens;
        var estimated = turn?.EstimatedInputTokens;
        yield return Messages.Get(LocalizationKeys.ChatContextInput, Count(reported), Count(estimated));
        yield return Messages.Get(LocalizationKeys.ChatContextUtilization, Fraction(reported, window), Fraction(estimated, window));
        if (turn is not null)
        {
            yield return Messages.Get(LocalizationKeys.ChatRequestStatus, turn.Receipt.RequestId, TurnStatus(turn.Receipt.Status));
        }
    }

    public static string DescribeHistory(HistorySummaryDto history)
    {
        var kind = Messages.Get(history.Purpose switch
        {
            HistoryPurpose.Main => LocalizationKeys.HistoryMain,
            HistoryPurpose.Module => LocalizationKeys.HistoryModule,
            HistoryPurpose.Task => LocalizationKeys.HistoryTask,
            HistoryPurpose.ContextSegment => LocalizationKeys.HistoryContext,
            HistoryPurpose.BudgetSegment => LocalizationKeys.HistoryBudget,
            _ => LocalizationKeys.ChatUnknown
        });
        var name = history.ScopeKey is { } scope ? $"{kind} · {scope}" : kind;
        return ChatScreen.Clean(name, singleLine: true);
    }

    public static string SessionState(SessionStatus status) => Messages.Get(status == SessionStatus.Archived
        ? LocalizationKeys.SessionArchived : LocalizationKeys.SessionActive);

    private static string TurnStatus(StoredTurnStatus status) => Messages.Get(status switch
    {
        StoredTurnStatus.Pending => LocalizationKeys.SessionRecoveryPending,
        StoredTurnStatus.Completed => LocalizationKeys.ChatReceived,
        StoredTurnStatus.Cancelled => LocalizationKeys.ChatCancelled,
        StoredTurnStatus.Interrupted => LocalizationKeys.SessionInterrupted,
        StoredTurnStatus.Rejected => LocalizationKeys.ChatWarning,
        _ => LocalizationKeys.RequestFailed
    });

    private static string Count(long? value) => value?.ToString("N0", CultureInfo.CurrentCulture)
        ?? Messages.Get(LocalizationKeys.ChatUnknown);

    private static string Fraction(long? tokens, int? window) => tokens is { } input && window is > 0
        ? ((decimal)input / window.Value).ToString("P1", CultureInfo.CurrentCulture)
        : Messages.Get(LocalizationKeys.ChatUnknown);

    private static string Money(SessionMoneyDto? value) => value is { } money
        ? $"{(money.AmountMicros / MicrosPerUnit).ToString("0.######", CultureInfo.CurrentCulture)} {money.Currency}"
        : Messages.Get(LocalizationKeys.ChatUnknown);

    private static string Costs(SessionMoneyDto[]? costs, bool emptyMeansNone) => costs switch
    {
        { Length: > 0 } => string.Join(" · ", costs.Select(Money)),
        { Length: 0 } when emptyMeansNone => Messages.Get(LocalizationKeys.ChatNone),
        _ => Messages.Get(LocalizationKeys.ChatUnknown)
    };
}
