namespace AICore.Modules.Modules.ClothingSearch.Plugins;

public sealed class ClothingSearchPlugin(IClothingProductSearch productSearch, ILogger<ClothingSearchPlugin> logger)
{
    private const string NegationPrefix = "nem ";
    private const string CorrectionSeparator = ", hanem ";
    private static readonly string[] Alternatives = ["vagy", "or", "или"];
    private static readonly Regex ClauseBreak = new(@"[.,;:!?\r\n]+|\b(?:hanem|de|but|но)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    private static readonly Regex Negation = new(@"\b(?:ne|nem|nélkül|kivéve|no|not|without|exclude|except|avoid|don['’]t|не|без|кроме|исключи)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    private static readonly string[] SizeSuffixes = ["-es", "-as", "-os", "-ös"];
    private static readonly string[] AccusativeSuffixes = ["t", "at", "et", "ot", "öt", "kat", "ket", "akat", "eket", "okat", "öket"];
    private static readonly string[] ExplicitCatalogRequests =
    [
        "Mutasd az összes terméket",
        "A teljes katalógust kérem",
        "Show all products",
        "Show the entire catalog",
        "Покажи все товары",
        "Покажите весь каталог"
    ];

    internal bool UsesAdvancedCatalog => productSearch.UsesAdvancedCatalog;

    internal Task<ClothingCatalogRevisionDto?> GetCatalogRevisionAsync(CancellationToken cancellationToken) =>
        productSearch.GetRevisionAsync(cancellationToken);

    internal Task<string?> GetBenchmarkFingerprintAsync(CancellationToken cancellationToken) =>
        productSearch.GetBenchmarkFingerprintAsync(cancellationToken);

    internal async Task<ClothingSearchPageDto?> SearchAdvancedAsync(string input, ClothingSearchIntentResult intent,
        ClothingSearchCriteriaDto? previous, ClothingCatalogRevisionDto? expectedCatalog, CancellationToken cancellationToken)
    {
        if (intent.Edits is not { Length: <= ClothingSearchCriteria.MaximumConditions } edits
            || (intent.AllProducts && edits.Length != 0)
            || ((intent.Reset || intent.AllProducts) && !HasEvidence(input, intent.ResetEvidence))
            || (intent.Sort is { } sort && (!Enum.IsDefined(sort) || !HasEvidence(input, intent.SortEvidence))))
        {
            return null;
        }

        var prior = !intent.Reset && !intent.AllProducts ? previous : null;
        var conditions = prior?.Conditions.ToList() ?? new List<ClothingSearchConditionDto>();
        foreach (var edit in edits)
        {
            if (edit is null || !HasEvidence(input, edit.Evidence))
            {
                return null;
            }

            switch (edit)
            {
                case { Operation: ClothingSearchEditOperation.Set, Condition: { } proposed, RemoveField: null, RemoveKind: null }:
                    var normalized = ClothingSearchCriteria.Normalize(proposed);
                    if (normalized is null || (normalized.Field == ClothingSearchField.Brand && !HasBrandEvidence(normalized, prior, edit.Evidence)))
                    {
                        return null;
                    }

                    conditions.RemoveAll(condition => condition.Field == normalized.Field && condition.Kind == normalized.Kind);
                    conditions.Add(normalized);
                    break;
                case { Operation: ClothingSearchEditOperation.Remove, Condition: null, RemoveField: { } field }:
                    if (!Enum.IsDefined(field) || edit.RemoveKind is { } kind && !Enum.IsDefined(kind))
                    {
                        return null;
                    }

                    conditions.RemoveAll(condition => condition.Field == field && (edit.RemoveKind is null || edit.RemoveKind == condition.Kind));
                    break;
                default:
                    return null;
            }
        }

        if (conditions.Count > ClothingSearchCriteria.MaximumConditions || (conditions.Count == 0 && !intent.AllProducts && prior is null))
        {
            return null;
        }

        var order = intent.Sort ?? prior?.Sort ?? ClothingSearchSort.Relevance;
        var criteria = new ClothingSearchCriteriaDto(conditions.ToArray(), order);
        return await productSearch.FindAdvancedAsync(new ClothingSearchQuery(criteria, 0, expectedCatalog), cancellationToken);
    }

    internal Task<ClothingSearchPageDto> NextPageAsync(ClothingSearchPageDto previous, CancellationToken cancellationToken) =>
        productSearch.FindAdvancedAsync(new ClothingSearchQuery(previous.Criteria, previous.Offset + previous.PageSize, previous.CatalogRevision),
            cancellationToken);

    internal async Task<ClothingSearchResult> SearchAsync(string input, ClothingIntentResult intent, LlmMessageDto[] history,
        CancellationToken cancellationToken)
    {
        var normalizedInput = input.Trim().Normalize();
        var priorUserMessages = history.Where(message => message.Role == HistoryEntryRole.User).Select(message => message.Text).Reverse().ToArray();
        var conditions = new List<ExtractionConditionDto>(intent.Conditions.Length);
        var issues = new List<ExtractionIssueDto>();
        var hasAmbiguousEvidence = false;
        foreach (var requested in intent.Conditions)
        {
            if (requested is null || !ClothingFields.Filterable.Contains(requested.Field, StringComparer.Ordinal)
                || !ClothingFields.IsValidFacetValue(requested.Value) || !Enum.IsDefined(requested.Kind))
            {
                issues.Add(new(ExtractionIssueCode.UnsupportedCondition));
                continue;
            }

            var normalizedValue = requested.Value.Normalize();
            var source = ContainsLabel(normalizedInput, normalizedValue, requested.Field) ? input
                : priorUserMessages.FirstOrDefault(message => ContainsLabel(message.Normalize(), normalizedValue, requested.Field));
            if (string.IsNullOrWhiteSpace(requested.Evidence) || source is null || !source.Contains(requested.Evidence, StringComparison.Ordinal)
                || !ContainsLabel(requested.Evidence.Normalize(), normalizedValue, requested.Field))
            {
                issues.Add(new(ExtractionIssueCode.UngroundedCondition, requested.Field, requested.Kind));
                continue;
            }

            var condition = new ExtractionConditionDto(requested.Kind, requested.Field, normalizedValue);
            var conflict = ClothingCatalog.FindConflict(condition, conditions);
            if (conflict is not null)
            {
                issues.Add(conflict);
                continue;
            }

            conditions.Add(condition);
            var normalizedSource = source.Trim().Normalize();
            hasAmbiguousEvidence |= HasPolarityConflict(normalizedSource, condition)
                || (source != input && Alternatives.Any(word => ContainsLabel(normalizedSource, word)));
        }

        if (issues.Count == 0 && (intent.AllProducts
            ? conditions.Count > 0 || !ExplicitCatalogRequests.Contains(normalizedInput.TrimEnd('.', '!', '?').TrimEnd(),
                StringComparer.OrdinalIgnoreCase)
            : conditions.Count == 0 || Alternatives.Any(word => ContainsLabel(normalizedInput, word))
                || hasAmbiguousEvidence || HasMisclassifiedCorrection(normalizedInput, conditions)))
        {
            issues.Add(new(ExtractionIssueCode.UncertainIntent));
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
            if (issues.Count == 0 && ContainsOmittedLabel(normalizedInput, facets, conditions))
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
            if (facet.Values.Any(value => ContainsLabel(input, value.Normalize(), facet.Field)
                && !conditions.Exists(condition => condition.Field == facet.Field
                    && ContainsLabel(condition.Value.Normalize(), value.Normalize(), facet.Field))))
            {
                return true;
            }
        }

        return false;
    }

    private static bool HasEvidence(string input, string? evidence) =>
        !string.IsNullOrWhiteSpace(evidence) && input.Contains(evidence, StringComparison.Ordinal);

    private static bool HasBrandEvidence(ClothingSearchConditionDto condition, ClothingSearchCriteriaDto? prior, string evidence)
    {
        if (condition.Values is not { } brands)
        {
            return false;
        }

        string normalizedEvidence;
        try
        {
            normalizedEvidence = evidence.Normalize();
        }
        catch (ArgumentException)
        {
            return false;
        }

        foreach (var brand in brands)
        {
            if (!ContainsLabel(normalizedEvidence, brand, ClothingFields.Brand)
                && prior?.Conditions.Any(previous => previous.Field == ClothingSearchField.Brand
                    && previous.Values?.Contains(brand, StringComparer.OrdinalIgnoreCase) == true) != true)
            {
                return false;
            }
        }

        return true;
    }

    private static bool HasMisclassifiedCorrection(string input, List<ExtractionConditionDto> conditions)
    {
        var separator = input.IndexOf(CorrectionSeparator, StringComparison.OrdinalIgnoreCase);
        if (!input.StartsWith(NegationPrefix, StringComparison.OrdinalIgnoreCase) || separator < NegationPrefix.Length)
        {
            return false;
        }

        var negative = input[NegationPrefix.Length..separator];
        var replacement = input[(separator + CorrectionSeparator.Length)..];
        var negated = conditions.FindAll(condition => ContainsLabel(negative, condition.Value.Normalize(), condition.Field));
        return negated.Exists(condition => condition.Kind != ExtractionConditionKind.Excluded)
            || conditions.Exists(condition => condition.Kind != ExtractionConditionKind.Required
                && negated.Exists(excluded => excluded.Field == condition.Field)
                && ContainsLabel(replacement, condition.Value.Normalize(), condition.Field));
    }

    private static bool HasPolarityConflict(string input, ExtractionConditionDto condition) =>
        (condition.Kind == ExtractionConditionKind.Excluded) != ClauseBreak.Split(input)
            .Any(clause => Negation.IsMatch(clause) && ContainsLabel(clause, condition.Value, condition.Field));

    private static bool ContainsLabel(string input, string value, string? field = null)
    {
        var inflects = field is ClothingFields.ProductType or ClothingFields.Audience or ClothingFields.Color;
        var longVowel = inflects ? char.ToLowerInvariant(value[^1]) switch { 'a' => 'á', 'e' => 'é', _ => '\0' } : '\0';
        for (var start = 0; start <= input.Length - value.Length; start++)
        {
            if (start > 0 && IsLabelCharacter(input[start - 1]))
            {
                continue;
            }

            var word = input.AsSpan(start);
            var ending = word[value.Length..];
            if (word.StartsWith(value, StringComparison.OrdinalIgnoreCase))
            {
                if (ending.IsEmpty || !IsLabelCharacter(ending[0]) || MatchesSuffix(ending, field))
                {
                    return true;
                }
            }
            else if (longVowel != '\0' && char.ToLowerInvariant(word[value.Length - 1]) == longVowel
                && word.StartsWith(value.AsSpan(0, value.Length - 1), StringComparison.OrdinalIgnoreCase)
                && MatchesSuffix(ending, field))
            {
                return true;
            }
        }

        return false;
    }

    private static bool MatchesSuffix(ReadOnlySpan<char> ending, string? field)
    {
        var accepted = field switch
        {
            ClothingFields.Size => SizeSuffixes,
            ClothingFields.ProductType or ClothingFields.Audience or ClothingFields.Color => AccusativeSuffixes,
            _ => Array.Empty<string>()
        };
        if (accepted.Length == 0)
        {
            return false;
        }

        var length = 0;
        while (length < ending.Length && IsLabelCharacter(ending[length]))
        {
            length++;
        }

        var suffix = ending[..length];
        foreach (var allowed in accepted)
        {
            if (suffix.Equals(allowed, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsLabelCharacter(char character) => char.IsLetterOrDigit(character) || character == '-';
}
