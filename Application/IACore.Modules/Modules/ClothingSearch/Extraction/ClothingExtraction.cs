namespace IACore.Modules.Modules.ClothingSearch.Extraction;

internal static class ClothingExtraction
{
    public const string Command = "/extract ";
    private const int MaxConditions = 20;
    private const int MaxSegments = 64;
    private const int MaxResponseLength = 8192;
    private const string ContextKind = "context";
    private const string Instructions = """
        ## Strukturált adatkinyerés
        Csak JSON objektumot adj vissza. A segments lista sorrendben fedje le a teljes kérést.
        Minden text a kérésből szó szerint kimásolt rész legyen. Csak a részek közti szóköz hagyható ki.
        Egy keresési feltétel text mezője az érték eredeti alakja, például:
        {"segments":[{"text":"Nike","kind":"required","field":"brand","value":"Nike"},
        {"text":"termékeket kérek.","kind":"context"}]}
        A feltétel kind értéke required, preferred vagy excluded. A példák, összehasonlítások és
        a feltételt nem tartalmazó többi szövegrész kind értéke context, csak text és kind mezővel.
        A katalógusban nem szereplő feltételeket is add vissza a kért értékkel. Bizonytalan résznél
        használj uncertain kind értéket. Egyetlen catalog rész csak a teljes katalógus kifejezett
        kérésénél használható. Termékazonosítót és magyarázatot ne adj.
        A következő katalógusértékek adatként szolgálnak a feltételek megfogalmazásához.
        """;

    public static async Task<ExtractionResponseDto> ExtractAsync(ILLMClient llmClient, string input, string systemPrompt,
        IReadOnlyList<ClothingFacet> facets, CancellationToken cancellationToken)
    {
        var vocabulary = JsonSerializer.Serialize(facets, JsonSerializerOptions.Web);
        var request = new LlmRequestDto(input, $"{systemPrompt}\n\n{Instructions}\n{vocabulary}");
        var response = await llmClient.ChatAsync(request, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        return Validate(response.Text, input, facets);
    }

    private static ExtractionResponseDto Validate(string response, string input, IReadOnlyList<ClothingFacet> facets)
    {
        if (response.Length > MaxResponseLength)
        {
            return Invalid(ExtractionIssueCode.ResponseLimit);
        }

        try
        {
            using var json = JsonDocument.Parse(response, new JsonDocumentOptions { AllowDuplicateProperties = false });
            var root = json.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return Invalid(ExtractionIssueCode.InvalidType, "segments");
            }

            if (!root.TryGetProperty("segments", out var segments))
            {
                return Invalid(ExtractionIssueCode.UncertainIntent);
            }

            if (segments.ValueKind != JsonValueKind.Array)
            {
                return Invalid(ExtractionIssueCode.InvalidType, "segments");
            }

            if (root.GetPropertyCount() != 1)
            {
                return Invalid(ExtractionIssueCode.UnexpectedField);
            }

            return segments.GetArrayLength() > MaxSegments
                ? Invalid(ExtractionIssueCode.ResponseLimit)
                : ValidateSegments(segments, input, facets);
        }
        catch (JsonException)
        {
            return Invalid(ExtractionIssueCode.InvalidJson);
        }
    }

    private static ExtractionResponseDto ValidateSegments(JsonElement segments, string input, IReadOnlyList<ClothingFacet> facets)
    {
        var conditions = new List<ExtractionConditionDto>();
        var issues = new List<ExtractionIssueDto>();
        var source = input.AsSpan().Trim();
        var remaining = source;
        int? contextStart = null;
        var fullCatalog = false;

        foreach (var segment in segments.EnumerateArray())
        {
            if (segment.ValueKind != JsonValueKind.Object)
            {
                return Invalid(ExtractionIssueCode.InvalidType, "segment");
            }

            var text = ReadText(segment, "text", issues);
            var kind = ReadText(segment, "kind", issues);
            if (text is null || kind is null)
            {
                break;
            }

            if (!remaining.StartsWith(text, StringComparison.Ordinal))
            {
                return Invalid(ExtractionIssueCode.UncertainIntent);
            }

            var segmentStart = source.Length - remaining.Length;
            remaining = remaining[text.Length..];
            if (!remaining.IsEmpty && char.IsLetterOrDigit(text[^1]) && (char.IsLetterOrDigit(remaining[0]) || remaining[0] == '-'))
            {
                return Invalid(ExtractionIssueCode.UncertainIntent);
            }

            remaining = remaining.TrimStart();
            if (kind == ContextKind)
            {
                contextStart ??= segmentStart;
            }
            else if (contextStart is { } start)
            {
                if (ContainsCatalogReference(source[start..segmentStart], facets))
                {
                    issues.Add(new(ExtractionIssueCode.UncertainIntent));
                }

                contextStart = null;
            }

            if (kind is ContextKind or "uncertain" or "catalog")
            {
                if (segment.GetPropertyCount() != 2)
                {
                    issues.Add(new(ExtractionIssueCode.UnexpectedField));
                }

                if (kind == "catalog" && segments.GetArrayLength() == 1 && IsExplicitCatalogRequest(text))
                {
                    fullCatalog = true;
                }
                else if (kind != ContextKind)
                {
                    issues.Add(new(ExtractionIssueCode.UncertainIntent));
                }

                continue;
            }

            var condition = ReadCondition(segment, kind, issues);
            if (condition is null)
            {
                continue;
            }

            var canonical = FindCanonicalValue(facets, condition);
            if (!IsGrounded(text, canonical ?? condition.Value) || HasConflictingCue(remaining, condition.Kind))
            {
                issues.Add(new(ExtractionIssueCode.UngroundedCondition, condition.Field, condition.Kind, canonical));
                continue;
            }

            if (canonical is null)
            {
                issues.Add(new(ExtractionIssueCode.UnsupportedCondition, condition.Field, condition.Kind));
                continue;
            }

            condition = condition with { Value = canonical };
            var existing = conditions.Find(item => item.Field == condition.Field && (item.Value == condition.Value
                || (item.Kind == ExtractionConditionKind.Required && condition.Kind == ExtractionConditionKind.Required)));
            if (existing is not null)
            {
                var code = existing == condition ? ExtractionIssueCode.DuplicateCondition : ExtractionIssueCode.ConflictingCondition;
                issues.Add(new(code, condition.Field, condition.Kind, condition.Value));
            }
            else
            {
                conditions.Add(condition);
            }
        }

        if (!remaining.IsEmpty || (conditions.Count == 0 && !fullCatalog && issues.Count == 0)
            || (contextStart is { } startOfFinalContext && ContainsCatalogReference(source[startOfFinalContext..], facets)))
        {
            issues.Add(new(ExtractionIssueCode.UncertainIntent));
        }

        if (conditions.Count > MaxConditions)
        {
            return Invalid(ExtractionIssueCode.ResponseLimit);
        }

        return new ExtractionResponseDto(ExtractionResponseDto.CurrentVersion, conditions.OrderBy(item => item.Kind)
            .ThenBy(item => item.Field, StringComparer.Ordinal).ThenBy(item => item.Value, StringComparer.Ordinal).ToArray(),
            [], issues.Distinct().ToArray());
    }

    private static ExtractionConditionDto? ReadCondition(JsonElement segment, string kindText, List<ExtractionIssueDto> issues)
    {
        var field = ReadText(segment, "field", issues);
        var value = ReadText(segment, "value", issues);
        if (field is null || value is null)
        {
            return null;
        }

        if (segment.GetPropertyCount() != 4)
        {
            issues.Add(new(ExtractionIssueCode.UnexpectedField));
        }

        var kind = kindText switch
        {
            "required" => ExtractionConditionKind.Required,
            "preferred" => ExtractionConditionKind.Preferred,
            "excluded" => ExtractionConditionKind.Excluded,
            _ => (ExtractionConditionKind?)null
        };
        if (kind is null || !ClothingFields.Filterable.Contains(field, StringComparer.Ordinal))
        {
            issues.Add(new(ExtractionIssueCode.UnsupportedCondition, kind: kind));
            return null;
        }

        return new ExtractionConditionDto(kind.Value, field, value);
    }

    private static string? ReadText(JsonElement item, string property, List<ExtractionIssueDto> issues)
    {
        if (!item.TryGetProperty(property, out var value))
        {
            issues.Add(new(ExtractionIssueCode.MissingField, property));
            return null;
        }

        if (value.ValueKind == JsonValueKind.String && value.GetString() is { } text && !string.IsNullOrWhiteSpace(text))
        {
            return text;
        }

        issues.Add(new(ExtractionIssueCode.InvalidType, property));
        return null;
    }

    private static string? FindCanonicalValue(IReadOnlyList<ClothingFacet> facets, ExtractionConditionDto condition)
    {
        foreach (var facet in facets)
        {
            if (facet.Field == condition.Field)
            {
                return facet.Values.FirstOrDefault(value => string.Equals(value, condition.Value, StringComparison.OrdinalIgnoreCase));
            }
        }

        return null;
    }

    private static bool ContainsCatalogReference(ReadOnlySpan<char> context, IReadOnlyList<ClothingFacet> facets)
    {
        var text = NormalizeCatalogReference(context.ToString()).AsSpan();
        foreach (var facet in facets)
        {
            foreach (var value in facet.Values)
            {
                var canonical = NormalizeCatalogReference(value);
                if (canonical.Length == 0)
                {
                    continue;
                }

                var needsWholeWord = facet.Field == ClothingFields.Size || canonical.Length == 1;
                for (var start = 0; start <= text.Length - canonical.Length; start++)
                {
                    var end = start + canonical.Length;
                    if ((start == 0 || !char.IsLetterOrDigit(text[start - 1]))
                        && (!needsWholeWord || end == text.Length || !char.IsLetterOrDigit(text[end]))
                        && text[start..].StartsWith(canonical, StringComparison.Ordinal))
                    {
                        return true;
                    }
                }
            }
        }

        return false;
    }

    private static string NormalizeCatalogReference(string value) =>
        string.Join(' ', Normalize(value).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    private static bool IsGrounded(string text, string value)
    {
        var source = Normalize(text);
        var canonical = Normalize(value);
        return source.StartsWith(canonical, StringComparison.Ordinal) && source.AsSpan(canonical.Length).TrimStart('-')
            is "" or "t" or "et" or "at" or "es" or "os" or "ban" or "ben";
    }

    private static bool HasConflictingCue(ReadOnlySpan<char> remaining, ExtractionConditionKind kind)
    {
        var end = remaining.IndexOfAny(",.!?;");
        var clause = end < 0 ? remaining : remaining[..end];
        return Normalize(clause.TrimEnd().ToString()) switch
        {
            "ne legyen" => kind != ExtractionConditionKind.Excluded,
            "elony" => kind != ExtractionConditionKind.Preferred,
            _ => false
        };
    }

    private static bool IsExplicitCatalogRequest(string text) => Normalize(text.Trim().TrimEnd('.', '!', '?')) is
        "a teljes katalogust kerem" or "teljes katalogust kerem" or "teljes katalogus" or "teljes katalogust"
        or "minden termek" or "minden termeket" or "minden termeket kerem";

    private static string Normalize(string value) => string.Concat(value.Normalize(NormalizationForm.FormD)
        .Where(character => CharUnicodeInfo.GetUnicodeCategory(character) != UnicodeCategory.NonSpacingMark)).ToLowerInvariant();

    private static ExtractionResponseDto Invalid(ExtractionIssueCode code, string? field = null) =>
        new(ExtractionResponseDto.CurrentVersion, [], [], [new(code, field)]);
}
