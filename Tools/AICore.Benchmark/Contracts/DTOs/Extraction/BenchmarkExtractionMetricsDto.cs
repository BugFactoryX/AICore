namespace AICore.Benchmark.Contracts.DTOs.Extraction;

public sealed record BenchmarkExtractionMetricsDto(int Planned, int Evaluated, int ExactResponses, int CorrectMatches,
    BenchmarkFieldMetricsDto[] Fields)
{
    public double? StructuredAccuracy => Evaluated > 0 ? (double)ExactResponses / Evaluated : null;
    public double? MatchAccuracy => Evaluated > 0 ? (double)CorrectMatches / Evaluated : null;
    public double? EvaluationCoverage => Planned > 0 ? (double)Evaluated / Planned : null;
}
