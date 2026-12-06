namespace IACore.Benchmark.Results.Mappers;

internal static class BenchmarkMapper
{
    public static BenchmarkRunStatusDto ToDto(this BenchmarkRunSnapshot run, BenchmarkCountsDto counts) =>
        new(run.Request.RequestId, run.Request.ProfileId, run.Fingerprint, run.Request.Parallelism, run.State, run.Target, counts, run.Error);

    public static BenchmarkFailedCaseDto ToFailedCaseDto(this BenchmarkCaseCheckpoint checkpoint) =>
        new(checkpoint.CaseId, checkpoint.Repetition,
            checkpoint.Outcome == BenchmarkOutcome.Started ? "Uncertain" : checkpoint.Outcome.ToString(),
            checkpoint.Score.ToString(), checkpoint.Extraction);
}
