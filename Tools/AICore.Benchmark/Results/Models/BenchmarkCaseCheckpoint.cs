namespace AICore.Benchmark.Results.Models;

internal sealed record BenchmarkCaseCheckpoint(int Sequence, string CaseId, int Repetition, bool Warmup,
    BenchmarkOutcome Outcome = BenchmarkOutcome.Started, double? DurationMs = null, BenchmarkScore Score = BenchmarkScore.Unscored,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    BenchmarkExtractionResultDto? Extraction = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] BenchmarkTurnResultDto[]? Turns = null)
{
    public bool MatchesCase(BenchmarkCaseCheckpoint other) =>
        Sequence == other.Sequence && CaseId == other.CaseId && Repetition == other.Repetition && Warmup == other.Warmup;
}
