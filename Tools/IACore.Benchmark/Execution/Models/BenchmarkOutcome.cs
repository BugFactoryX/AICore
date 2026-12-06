namespace IACore.Benchmark.Execution.Models;

internal enum BenchmarkOutcome
{
    Started,
    Succeeded,
    Failed,
    ProviderTimeout,
    ClientTimeout,
    Cancelled
}
