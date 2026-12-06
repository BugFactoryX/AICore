namespace IACore.Benchmark.Contracts.DTOs.Extraction;

public sealed record BenchmarkFieldComparisonDto(ExtractionConditionKind Kind, string Field, string[] Expected, string[] Actual)
{
    public bool Matches => Expected.SequenceEqual(Actual, StringComparer.Ordinal);
}
