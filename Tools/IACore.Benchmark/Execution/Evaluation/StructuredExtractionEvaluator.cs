namespace IACore.Benchmark.Execution.Evaluation;

internal static class StructuredExtractionEvaluator
{
    public const string Revision = "structured-extraction/1";
    private const int MaxConditions = 20;
    private const int MaxIssues = 64;
    private const int MaxEnvelopeLength = 16 * 1024;
    private static readonly JsonSerializerOptions WireOptions = new(JsonSerializerOptions.Strict)
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    public static bool IsValidExpectation(BenchmarkExtractionExpectationDto expected) =>
        HasValidValues(expected.Conditions, expected.MatchedIds);

    public static BenchmarkExtractionResultDto Evaluate(BenchmarkExtractionExpectationDto expected, string response)
    {
        var actual = ReadResponse(response);
        var fields = new List<BenchmarkFieldComparisonDto>();
        foreach (var condition in expected.Conditions.Concat(actual.Conditions))
        {
            if (!fields.Any(field => field.Kind == condition.Kind && field.Field == condition.Field))
            {
                fields.Add(new(condition.Kind, condition.Field, GetFieldValues(expected.Conditions, condition),
                    GetFieldValues(actual.Conditions, condition)));
            }
        }

        var valid = actual.Issues.Length == 0;
        var matchesCorrect = valid && expected.MatchedIds.Length == actual.MatchedIds.Length
            && expected.MatchedIds.All(id => actual.MatchedIds.Contains(id, StringComparer.Ordinal));
        return new BenchmarkExtractionResultDto(valid && fields.All(field => field.Matches), matchesCorrect,
            fields.OrderBy(field => field.Kind).ThenBy(field => field.Field, StringComparer.Ordinal).ToArray(),
            expected.MatchedIds, actual.MatchedIds, actual.Issues);
    }

    private static string[] GetFieldValues(ExtractionConditionDto[] conditions, ExtractionConditionDto field) =>
        conditions.Where(item => item.Kind == field.Kind && item.Field == field.Field)
            .Select(item => item.Value).Order(StringComparer.Ordinal).ToArray();

    private static ExtractionResponseDto ReadResponse(string response)
    {
        if (response.Length > MaxEnvelopeLength)
        {
            return Invalid(ExtractionIssueCode.InvalidExtractionEnvelope);
        }

        try
        {
            var result = JsonSerializer.Deserialize<ExtractionResponseDto>(response, WireOptions);
            return result is { Version: ExtractionResponseDto.CurrentVersion, Issues.Length: <= MaxIssues }
                && HasValidValues(result.Conditions, result.MatchedIds) && result.Issues.All(IsSafeIssue)
                ? result : Invalid(ExtractionIssueCode.InvalidExtractionEnvelope);
        }
        catch (JsonException)
        {
            return Invalid(ExtractionIssueCode.InvalidJson);
        }
    }

    private static bool HasValidValues(ExtractionConditionDto[] conditions, string[] ids) =>
        conditions is { Length: <= MaxConditions } && ids is { Length: <= MaxConditions }
        && conditions.All(item => item is not null && Enum.IsDefined(item.Kind) && IsToken(item.Field) && IsLabel(item.Value))
        && conditions.Distinct().Count() == conditions.Length
        && ids.All(IsToken) && ids.Distinct(StringComparer.Ordinal).Count() == ids.Length;

    private static bool IsSafeIssue(ExtractionIssueDto issue) =>
        issue is not null && IsToken(issue.Code) && (issue.Field is null || IsToken(issue.Field))
        && (issue.Kind is not { } kind || Enum.IsDefined(kind)) && (issue.ActualValue is null || IsLabel(issue.ActualValue));

    private static bool IsToken(string value) => value is { Length: > 0 and <= 60 }
        && value.All(character => char.IsAsciiLetterOrDigit(character) || character is '-' or '_');

    private static bool IsLabel(string value) => value is { Length: > 0 and <= 60 }
        && value.All(character => char.IsLetterOrDigit(character) || character is ' ' or '-');

    private static ExtractionResponseDto Invalid(ExtractionIssueCode code) =>
        new(ExtractionResponseDto.CurrentVersion, [], [], [new(code)]);
}
