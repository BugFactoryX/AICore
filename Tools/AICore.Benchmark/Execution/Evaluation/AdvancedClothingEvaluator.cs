namespace AICore.Benchmark.Execution.Evaluation;

internal static class AdvancedClothingEvaluator
{
    public const string Revision = "clothing-dialogue/2";
    public const string PreviousRevision = "clothing-dialogue/1";

    public static BenchmarkTurnEvaluationDto? Evaluate(BenchmarkSearchExpectationDto expected, ClothingSearchCriteriaDto? previous,
        ChatResponseDto response, bool? isolated, bool? noModelCall)
    {
        var page = response.ClothingSearch;
        var intent = response.ClothingSearchOutcome switch
        {
            null when page is { Version: ClothingSearchPageDto.CurrentVersion, Criteria.Conditions: not null, Products: not null } => BenchmarkSearchIntent.Search,
            ClothingSearchOutcome.Conversation when page is null => BenchmarkSearchIntent.Conversation,
            ClothingSearchOutcome.Clarification when page is null => BenchmarkSearchIntent.Clarification,
            ClothingSearchOutcome.InvalidCriteria when page is null => BenchmarkSearchIntent.InvalidCriteria,
            ClothingSearchOutcome.PageUnavailable when page is null => BenchmarkSearchIntent.PageUnavailable,
            _ => (BenchmarkSearchIntent?)null
        };
        if (intent is null)
        {
            return null;
        }

        var intentCorrect = intent == expected.Intent;
        if (expected is not { Criteria: { } criteria, Products: { } products })
        {
            return new BenchmarkTurnEvaluationDto(intentCorrect, HistoryIsolation: isolated, NoModelCall: noModelCall);
        }

        if (page is null)
        {
            var missing = criteria.Conditions.Select(condition => new BenchmarkConditionDifferenceDto(condition.Field, condition.Kind)).ToArray();
            return new BenchmarkTurnEvaluationDto(false,
                Required: missing.Any(condition => condition.Kind == ExtractionConditionKind.Required) ? false : null,
                Preferred: missing.Any(condition => condition.Kind == ExtractionConditionKind.Preferred) ? false : null,
                Excluded: missing.Any(condition => condition.Kind == ExtractionConditionKind.Excluded) ? false : null,
                NumericRange: criteria.Conditions.Any(condition => condition.Match == ClothingSearchMatch.Range) ? false : null,
                Extraction: false, ProductMatch: false, VariantMatch: false, Ranking: false,
                HistoryIsolation: isolated, NoModelCall: noModelCall)
            { Differences = missing };
        }

        return EvaluatePage(criteria, products, expected, previous, page, isolated, noModelCall);
    }

    private static BenchmarkTurnEvaluationDto? EvaluatePage(ClothingSearchCriteriaDto criteria, BenchmarkExpectedProductDto[] products,
        BenchmarkSearchExpectationDto expected, ClothingSearchCriteriaDto? previous, ClothingSearchPageDto page, bool? isolated, bool? noModelCall)
    {
        var actual = page.Criteria.Conditions;
        if (actual.Any(condition => condition is null || !Enum.IsDefined(condition.Field) || !Enum.IsDefined(condition.Kind))
            || page.Products.Any(product => product is null || product.Variants is null || product.Variants.Any(variant => variant is null)))
        {
            return null;
        }

        var keys = criteria.Conditions.Concat(actual).Select(condition => (condition.Field, condition.Kind)).Distinct().ToArray();
        var differences = keys.Where(key => !SameField(criteria.Conditions, actual, key))
            .Select(key => new BenchmarkConditionDifferenceDto(key.Field, key.Kind)).ToArray();
        var numeric = criteria.Conditions.Concat(actual).Where(condition => condition.Match == ClothingSearchMatch.Range)
            .Select(condition => (condition.Field, condition.Kind)).Distinct().ToArray();
        var ids = products.Select(product => product.Id).ToArray();
        var actualIds = page.Products.Select(product => product.ProductId).ToArray();
        var pageMatches = page.Offset == expected.Offset && page.Total == expected.Total && page.PageSize == BenchmarkLimits.MaxResultPageSize;
        var productMatch = pageMatches && SameValues(ids, actualIds);
        var variantMatch = productMatch && products.All(product => page.Products.Any(candidate => candidate.ProductId == product.Id
            && SameValues(product.Skus, candidate.Variants.Select(variant => variant.Sku))));
        var rank = variantMatch && page.Criteria.Sort == criteria.Sort && ids.SequenceEqual(actualIds, StringComparer.Ordinal)
            && products.Zip(page.Products).All(pair => pair.First.Skus.SequenceEqual(pair.Second.Variants.Select(variant => variant.Sku), StringComparer.Ordinal));

        var (retention, modification) = ContextChecks(previous, criteria.Conditions, actual);
        return new BenchmarkTurnEvaluationDto(true,
            KindCorrect(keys, differences, ExtractionConditionKind.Required), KindCorrect(keys, differences, ExtractionConditionKind.Preferred),
            KindCorrect(keys, differences, ExtractionConditionKind.Excluded),
            numeric.Length > 0 ? numeric.All(key => SameField(criteria.Conditions, actual, key)) : null,
            differences.Length == 0 && criteria.Sort == page.Criteria.Sort, productMatch, variantMatch, rank,
            retention, modification, isolated, noModelCall)
        { Differences = differences };
    }

    private static (bool? Retention, bool? Modification) ContextChecks(ClothingSearchCriteriaDto? previous,
        ClothingSearchConditionDto[] expected, ClothingSearchConditionDto[] actual)
    {
        if (previous is null)
        {
            return (null, null);
        }

        var keys = previous.Conditions.Concat(expected).Select(condition => (condition.Field, condition.Kind)).Distinct().ToArray();
        var retained = keys.Where(key => SameField(previous.Conditions, expected, key)).ToArray();
        var modified = keys.Where(key => !SameField(previous.Conditions, expected, key)).ToArray();
        return (retained.Length > 0 ? retained.All(key => SameField(expected, actual, key)) : null,
            modified.Length > 0 ? modified.All(key => SameField(expected, actual, key)) : null);
    }

    private static bool SameField(ClothingSearchConditionDto[] expected, ClothingSearchConditionDto[] actual,
        (ClothingSearchField Field, ExtractionConditionKind Kind) key)
    {
        var left = expected.Where(condition => (condition.Field, condition.Kind) == key).ToArray();
        var right = actual.Where(condition => (condition.Field, condition.Kind) == key).ToArray();
        return left.Length == 0 && right.Length == 0 || left is [var first] && right is [var second]
            && (first with { Values = null }) == (second with { Values = null })
            && SameValues(first.Values ?? [], second.Values ?? []);
    }

    private static bool? KindCorrect((ClothingSearchField Field, ExtractionConditionKind Kind)[] keys,
        BenchmarkConditionDifferenceDto[] differences, ExtractionConditionKind kind) =>
        keys.Any(key => key.Kind == kind) ? differences.All(item => item.Kind != kind) : null;

    private static bool SameValues(IEnumerable<string> left, IEnumerable<string> right) =>
        left.Order(StringComparer.Ordinal).SequenceEqual(right.Order(StringComparer.Ordinal), StringComparer.Ordinal);
}
