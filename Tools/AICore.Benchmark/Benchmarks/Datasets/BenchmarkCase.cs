namespace AICore.Benchmark.Benchmarks.Datasets;

internal sealed record BenchmarkCase(string Id, string Prompt = "", string[]? ExpectedIds = null,
    BenchmarkExtractionExpectationDto? ExpectedExtraction = null, BenchmarkDialogueTurnDto[]? Turns = null);
