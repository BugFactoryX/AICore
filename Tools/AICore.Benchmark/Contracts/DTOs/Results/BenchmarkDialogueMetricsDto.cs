namespace AICore.Benchmark.Contracts.DTOs.Results;

public enum BenchmarkAccuracyMetric
{
    Intent,
    RequiredCondition,
    PreferredCondition,
    ExcludedCondition,
    NumericRange,
    FullExtraction,
    ProductMatch,
    VariantMatch,
    Ranking,
    ContextRetention,
    ConditionModification,
    HistoryIsolation,
    NoModelCall
}

public sealed record BenchmarkAccuracyDto(BenchmarkAccuracyMetric Metric, int Correct, int Samples)
{
    public double? Accuracy => Samples == 0 ? null : (double)Correct / Samples;
}

public sealed record BenchmarkMeanCostDto(string Currency, decimal AmountMicros);

public sealed record BenchmarkUsageMetricsDto(ModelTokensDto? ProviderTokens, SessionMoneyDto[]? EstimatedCosts,
    long ObservedModelCalls, long ReportedCalls, long UncertainCalls, int UnknownUsageTurns, double? UsageCoverage,
    double? AverageContextWindowUtilization);

public sealed record BenchmarkDialogueMetricsDto(int PlannedTurns, int ObservedTurns, int EvaluatedTurns, int CorrectTurns,
    int PlannedConversations, int CorrectConversations, BenchmarkAccuracyDto[] Accuracy, BenchmarkUsageMetricsDto Usage,
    double? AverageTokensPerCorrectTurn, BenchmarkMeanCostDto[]? AverageEstimatedCostPerSuccessfulConversation)
{
    public double TurnSuccessRate => (double)CorrectTurns / PlannedTurns;
    public double ConversationSuccessRate => (double)CorrectConversations / PlannedConversations;
}

public sealed record BenchmarkConversationResultDto(string CaseId, int Repetition, BenchmarkOutcome Outcome, bool Correct,
    BenchmarkTurnResultDto[] Turns, BenchmarkUsageMetricsDto Usage);
