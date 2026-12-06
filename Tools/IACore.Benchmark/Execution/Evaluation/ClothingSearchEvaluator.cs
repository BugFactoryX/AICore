using System.Text.RegularExpressions;

namespace IACore.Benchmark.Execution.Evaluation;

internal sealed class ClothingSearchEvaluator : IBenchmarkEvaluator
{
    private const string AnswerLabel = "TALÁLAT:";
    private const int MaxAnswerLength = 8192;
    private const int CatalogIdLength = 7;
    private static readonly Regex CatalogId = new(@"\bDEMO-[0-9]{2}\b",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase | RegexOptions.NonBacktracking);

    public string ModuleId => "ClothingSearch";
    public string Revision => "clothing-search/1";

    public BenchmarkScore Evaluate(BenchmarkCase testCase, string answer)
    {
        if (answer.Length > MaxAnswerLength)
        {
            return BenchmarkScore.Unscored;
        }

        string? value = null;
        using var lines = new StringReader(answer);
        while (lines.ReadLine() is { } line)
        {
            var text = line.Trim().Replace("**", string.Empty, StringComparison.Ordinal);
            if (text.StartsWith(AnswerLabel, StringComparison.OrdinalIgnoreCase))
            {
                if (value is not null)
                {
                    return BenchmarkScore.Unscored;
                }

                value = text[AnswerLabel.Length..].Trim();
            }
        }

        if (value is null || !testCase.ExpectedIds.All(IsCatalogId))
        {
            return BenchmarkScore.Unscored;
        }

        HashSet<string> actual = new(StringComparer.OrdinalIgnoreCase);
        if (string.Equals(value, "NINCS", StringComparison.OrdinalIgnoreCase))
        {
            if (CatalogId.IsMatch(answer))
            {
                return BenchmarkScore.Unscored;
            }
        }
        else
        {
            foreach (var identifier in value.Split(',', StringSplitOptions.TrimEntries))
            {
                if (!IsCatalogId(identifier))
                {
                    return BenchmarkScore.Unscored;
                }

                actual.Add(identifier);
            }

            if (CatalogId.Matches(answer).Any(match => !actual.Contains(match.Value)))
            {
                return BenchmarkScore.Unscored;
            }
        }

        return actual.SetEquals(testCase.ExpectedIds) ? BenchmarkScore.Correct : BenchmarkScore.Incorrect;
    }

    private static bool IsCatalogId(string id) => id.Length == CatalogIdLength && CatalogId.IsMatch(id);
}
