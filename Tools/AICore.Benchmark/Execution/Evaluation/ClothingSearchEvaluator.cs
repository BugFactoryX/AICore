namespace AICore.Benchmark.Execution.Evaluation;

internal sealed class ClothingSearchEvaluator : IBenchmarkEvaluator
{
    private const string ExtractCommand = "/extract ";

    public string ModuleId => "ClothingSearch";
    public string Revision => "clothing-search/2";

    public ChatRequestDto CreateRequest(BenchmarkCase testCase) =>
        new(testCase.Prompt.StartsWith(ExtractCommand, StringComparison.Ordinal) ? testCase.Prompt : ExtractCommand + testCase.Prompt);

    public BenchmarkScore Evaluate(BenchmarkCase testCase, string answer)
    {
        if (testCase.ExpectedIds is not { } expectedIds)
        {
            return BenchmarkScore.Unscored;
        }

        var result = StructuredExtractionEvaluator.ReadResponse(answer);
        if (result.Issues.Length > 0 && (result.MatchedIds.Length > 0 || result.Issues.Any(issue => issue is not
            { IssueCode: ExtractionIssueCode.UnsupportedCondition, Kind: ExtractionConditionKind.Required, Field: not null })))
        {
            return BenchmarkScore.Unscored;
        }

        return result.MatchedIds.Length == expectedIds.Length && expectedIds.All(id => result.MatchedIds.Contains(id, StringComparer.OrdinalIgnoreCase))
            ? BenchmarkScore.Correct : BenchmarkScore.Incorrect;
    }
}
