namespace AICore.Benchmark.Benchmarks.Datasets;

internal sealed record BenchmarkDataset(int Version, BenchmarkCase[] Cases, BenchmarkCatalogDto? Catalog = null);
