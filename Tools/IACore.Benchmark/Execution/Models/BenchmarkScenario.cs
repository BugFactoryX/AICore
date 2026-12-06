namespace IACore.Benchmark.Execution.Models;

internal sealed record BenchmarkScenario(BenchmarkProfile Profile, BenchmarkCase[] Cases, string Fingerprint);
