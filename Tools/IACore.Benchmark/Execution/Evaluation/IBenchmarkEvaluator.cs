namespace IACore.Benchmark.Execution.Evaluation;

internal interface IBenchmarkEvaluator
{
    string ModuleId { get; }
    string Revision { get; }
    BenchmarkScore Evaluate(BenchmarkCase testCase, string answer);
}
