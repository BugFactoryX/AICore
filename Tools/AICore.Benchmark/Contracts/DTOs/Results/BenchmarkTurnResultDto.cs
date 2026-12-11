namespace AICore.Benchmark.Contracts.DTOs.Results;

public sealed record BenchmarkConditionDifferenceDto(ClothingSearchField Field, ExtractionConditionKind Kind);

public sealed record BenchmarkTurnEvaluationDto(bool Intent, bool? Required = null, bool? Preferred = null, bool? Excluded = null,
    bool? NumericRange = null, bool? Extraction = null, bool? ProductMatch = null, bool? VariantMatch = null, bool? Ranking = null,
    bool? ContextRetention = null, bool? ConditionModification = null, bool? HistoryIsolation = null, bool? NoModelCall = null)
{
    public BenchmarkConditionDifferenceDto[]? Differences { get; init; }
    internal bool Correct => Intent && Required != false && Preferred != false && Excluded != false && NumericRange != false
        && Extraction != false && ProductMatch != false && VariantMatch != false && Ranking != false && ContextRetention != false
        && ConditionModification != false && HistoryIsolation != false && NoModelCall != false;
}

public sealed record BenchmarkTurnUsageDto(ModelTokensDto? ProviderTokens, SessionMoneyDto[]? EstimatedCosts,
    long ReportedCalls, long ModelCalls, long UncertainCalls, double? ContextWindowUtilization);

public sealed record BenchmarkTurnResultDto(int Number, BenchmarkOutcome Outcome, double DurationMs, bool? Correct,
    BenchmarkTurnEvaluationDto? Evaluation, BenchmarkTurnUsageDto? Usage, string? EffectivePromptSha256);
