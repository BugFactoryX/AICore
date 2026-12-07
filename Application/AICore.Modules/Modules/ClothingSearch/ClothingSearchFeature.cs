namespace AICore.Modules.Modules.ClothingSearch;

public sealed class ClothingSearchFeature(IClothingProductSearch productSearch, ILogger<ClothingSearchFeature> logger)
{
    internal async Task<ClothingSearchResult> SearchAsync(string input, ClothingIntentResult intent, CancellationToken cancellationToken)
    {
        var conditions = new List<ExtractionConditionDto>(intent.Conditions.Length);
        var issues = new List<ExtractionIssueDto>();
        foreach (var requested in intent.Conditions)
        {
            if (requested is null || !ClothingFields.Filterable.Contains(requested.Field, StringComparer.Ordinal)
                || !ClothingFields.IsValidFacetValue(requested.Value) || !Enum.IsDefined(requested.Kind))
            {
                issues.Add(new(ExtractionIssueCode.UnsupportedCondition));
                continue;
            }

            if (string.IsNullOrWhiteSpace(requested.Evidence) || !input.Contains(requested.Evidence, StringComparison.Ordinal)
                || ((requested.Field is ClothingFields.Brand or ClothingFields.Size)
                    && (!requested.Evidence.Contains(requested.Value, StringComparison.OrdinalIgnoreCase)
                        || !ContainsLabel(input, requested.Value))))
            {
                issues.Add(new(ExtractionIssueCode.UngroundedCondition, requested.Field, requested.Kind));
                continue;
            }

            var condition = new ExtractionConditionDto(requested.Kind, requested.Field, requested.Value);
            var conflict = ClothingCatalog.FindConflict(condition, conditions);
            if (conflict is not null)
            {
                issues.Add(conflict);
                continue;
            }

            conditions.Add(condition);
        }

        if (issues.Count == 0 && !intent.AllProducts)
        {
            var facets = await productSearch.GetFacetsAsync(cancellationToken);
            var canonicalConditions = new List<ExtractionConditionDto>(conditions.Count);
            foreach (var condition in conditions)
            {
                var canonical = ClothingCatalog.FindCanonicalCondition(condition, facets);
                if (canonical is null)
                {
                    issues.Add(new(ExtractionIssueCode.UnsupportedCondition, condition.Field, condition.Kind));
                }
                else
                {
                    canonicalConditions.Add(canonical);
                }
            }

            conditions = canonicalConditions;
            if (issues.Count == 0 && ContainsOmittedLabel(input, facets, conditions))
            {
                issues.Add(new(ExtractionIssueCode.UncertainIntent));
            }
        }

        IReadOnlyList<ClothingProduct> products = issues.Count == 0
            ? await productSearch.FindAsync(conditions, cancellationToken)
            : [];
        logger.LogInformation("Clothing search finished with {ResultCount} results and {IssueCount} validation issues.", products.Count, issues.Count);
        return new ClothingSearchResult(new ExtractionResponseDto(ExtractionResponseDto.CurrentVersion, conditions.OrderBy(item => item.Kind)
            .ThenBy(item => item.Field, StringComparer.Ordinal).ThenBy(item => item.Value, StringComparer.Ordinal).ToArray(),
            products.Select(product => product.ProductId).ToArray(), issues.Distinct().ToArray()), products);
    }

    private static bool ContainsOmittedLabel(string input, IReadOnlyList<ClothingFacet> facets,
        List<ExtractionConditionDto> conditions)
    {
        foreach (var facet in facets)
        {
            if (facet.Values.Any(value => ContainsLabel(input, value)
                && !conditions.Exists(condition => condition.Field == facet.Field && ContainsLabel(condition.Value, value))))
            {
                return true;
            }
        }

        return false;
    }

    private static bool ContainsLabel(string input, string value)
    {
        for (var start = 0; start <= input.Length - value.Length; start++)
        {
            var end = start + value.Length;
            if ((start == 0 || !char.IsLetterOrDigit(input[start - 1]))
                && (end == input.Length || !char.IsLetterOrDigit(input[end]))
                && input.AsSpan(start).StartsWith(value, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }
}
