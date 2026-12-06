namespace IACore.Benchmark.Execution;

internal static class BenchmarkLimits
{
    public const int MaxParallelism = 2;
    public const int MaxCaseIdLength = 60;

    public static readonly TimeSpan FinalizationTimeout = TimeSpan.FromSeconds(5);
}
