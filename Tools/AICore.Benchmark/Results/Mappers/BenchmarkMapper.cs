namespace AICore.Benchmark.Results.Mappers;

internal static class BenchmarkMapper
{
    public static BenchmarkRunStatusDto ToDto(this BenchmarkRunSnapshot run, BenchmarkCountsDto counts) =>
        new BenchmarkRunStatusDto(run.Request.RequestId, run.Request.ProfileId, run.Fingerprint, run.Request.Parallelism, run.State,
            run.Target, counts, run.Error)
        { Plan = run.Plan };

    public static BenchmarkFailedCaseDto ToFailedCaseDto(this BenchmarkCaseCheckpoint checkpoint) =>
        new BenchmarkFailedCaseDto(checkpoint.CaseId, checkpoint.Repetition,
            checkpoint.Outcome == BenchmarkOutcome.Started ? "Uncertain" : checkpoint.Outcome.ToString(),
            checkpoint.Score.ToString(), checkpoint.Extraction)
        { Turns = checkpoint.Turns };
}
