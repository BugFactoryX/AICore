namespace IACore.Benchmark.Results.Models;

internal sealed record BenchmarkRunSnapshot(BenchmarkRunRequestDto Request, string Fingerprint, DateTimeOffset CreatedAtUtc,
    int PlannedCases, BenchmarkRunState State, ActiveModuleDto? Target = null, double? MeasuredSeconds = 0,
    BenchmarkError? Error = null, string? EvaluatorRevision = null)
{
    public bool IsActive() => State is BenchmarkRunState.Starting or BenchmarkRunState.Running or BenchmarkRunState.Cancelling;
}
