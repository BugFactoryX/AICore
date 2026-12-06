namespace IACore.Benchmark.Contracts.DTOs;

public sealed record BenchmarkCountsDto(int Planned, int Succeeded, int Failed, int ProviderTimeouts,
    int ClientTimeouts, int Cancelled, int Uncertain, int Correct, int Incorrect, int Unscored)
{
    public int Executed => Succeeded + Failed + ProviderTimeouts + ClientTimeouts + Cancelled + Uncertain;
}
