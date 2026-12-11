namespace AICore.Benchmark.Execution.Models;

internal sealed record BenchmarkScenario(BenchmarkOptions Profile, BenchmarkCase[] Cases, string Fingerprint, BenchmarkCatalogDto? Catalog);
