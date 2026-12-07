namespace AICore.Benchmark.Contracts.DTOs.Extraction;

public sealed record BenchmarkFieldMetricsDto(ExtractionConditionKind Kind, string Field, int Correct, int Evaluated)
{
    public double Accuracy => (double)Correct / Evaluated;
}
