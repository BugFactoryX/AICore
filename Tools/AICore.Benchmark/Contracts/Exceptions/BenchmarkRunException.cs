namespace AICore.Benchmark.Contracts.Exceptions;

public sealed class BenchmarkRunException(BenchmarkError error) : Exception(error.ToString())
{
    public BenchmarkError Error { get; } = error;
}
