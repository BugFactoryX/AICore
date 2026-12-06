namespace IACore.Benchmark.Benchmarks.Profiles;

public sealed record BenchmarkProfile(string Id, string ModuleId, string DatasetId, int MaxParallelism,
    int WarmupRequests, int Repetitions, int ConnectionTimeoutSeconds, int CaseTimeoutSeconds, int RunTimeoutSeconds)
{
    public const string SectionName = "BenchmarkProfile";
}
