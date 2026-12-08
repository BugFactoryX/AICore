namespace AICore.Benchmark.Execution.Evaluation;

internal interface IBenchmarkEvaluator
{
    string ModuleId { get; }
    string Revision { get; }
    ChatRequestDto CreateRequest(BenchmarkCase testCase);
    BenchmarkScore Evaluate(BenchmarkCase testCase, string answer);
}
