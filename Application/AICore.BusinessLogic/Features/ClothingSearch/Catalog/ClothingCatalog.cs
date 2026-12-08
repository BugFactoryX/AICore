namespace AICore.BusinessLogic.Features.ClothingSearch.Catalog;

public static class ClothingCatalog
{
    public static ExtractionIssueDto? FindConflict(ExtractionConditionDto condition, IReadOnlyList<ExtractionConditionDto> conditions)
    {
        var existing = conditions.FirstOrDefault(item => item.Field == condition.Field
            && (string.Equals(item.Value, condition.Value, StringComparison.OrdinalIgnoreCase)
                || (item.Kind == ExtractionConditionKind.Required && condition.Kind == ExtractionConditionKind.Required)));
        if (existing is null)
        {
            return null;
        }

        var duplicate = existing.Kind == condition.Kind && string.Equals(existing.Value, condition.Value, StringComparison.OrdinalIgnoreCase);
        var issue = duplicate ? ExtractionIssueCode.DuplicateCondition : ExtractionIssueCode.ConflictingCondition;
        return new ExtractionIssueDto(issue, condition.Field, condition.Kind);
    }

    public static ExtractionConditionDto? FindCanonicalCondition(ExtractionConditionDto condition, IReadOnlyList<ClothingFacet> facets)
    {
        var values = facets.FirstOrDefault(facet => facet.Field == condition.Field)?.Values;
        var normalizedValue = condition.Value.Normalize();
        var canonical = values?.FirstOrDefault(value => string.Equals(value.Normalize(), normalizedValue, StringComparison.OrdinalIgnoreCase));
        return canonical is null ? null : condition with { Value = canonical };
    }
}
