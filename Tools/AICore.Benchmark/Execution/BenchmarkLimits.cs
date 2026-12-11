namespace AICore.Benchmark.Execution;

internal static class BenchmarkLimits
{
    public const int MaxParallelism = 2;
    public const int MaxCaseIdLength = 60;
    public const int MaxResultPageSize = 10;
    public const int MaxDialogueTurns = 6;
    public const int Sha256HexLength = 64;

    public static readonly TimeSpan FinalizationTimeout = TimeSpan.FromSeconds(5);
}
