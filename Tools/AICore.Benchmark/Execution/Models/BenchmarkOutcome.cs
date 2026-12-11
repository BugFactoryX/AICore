namespace AICore.Benchmark.Execution.Models;

public enum BenchmarkOutcome
{
    Started,
    Succeeded,
    Failed,
    ProviderTimeout,
    ClientTimeout,
    Cancelled,
    Uncertain
}
