namespace AICore.Modules.Modules.ClothingSearch.Extraction;

internal sealed record ClothingIntentResult(ClothingIntent Intent, ClothingRequestedCondition[] Conditions, bool AllProducts = false,
    string? Reply = null, [property: JsonIgnore] ExtractionIssueCode? Issue = null);
