namespace IACore.Benchmark.Results.Mappers;

internal static class BenchmarkMapper
{
    public static BenchmarkRunStatusDto ToDto(this BenchmarkRunSnapshot run, BenchmarkCountsDto counts) =>
        new(run.Request.RequestId, run.Request.ProfileId, run.Fingerprint, run.Request.Parallelism, run.State, run.Target, counts, run.Error);
}
