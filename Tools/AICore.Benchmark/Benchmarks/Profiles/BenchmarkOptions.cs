namespace AICore.Benchmark.Benchmarks.Profiles;

public sealed class BenchmarkOptions
{
    public const string SectionName = "BenchmarkProfile";

    public required string Id { get; init; }
    public required string ModuleId { get; init; }
    public required string DatasetId { get; init; }
    public required int MaxParallelism { get; init; }
    public required int WarmupRequests { get; init; }
    public required int Repetitions { get; init; }
    public required int ConnectionTimeoutSeconds { get; init; }
    public required int CaseTimeoutSeconds { get; init; }
    public required int RunTimeoutSeconds { get; init; }
}
