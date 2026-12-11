namespace AICore.Modules.Modules.ClothingSearch.Extraction;

internal enum ClothingSearchEditOperation
{
    Set,
    Remove
}

internal sealed record ClothingSearchEdit(ClothingSearchEditOperation Operation, string Evidence, ClothingSearchConditionDto? Condition = null,
    ClothingSearchField? RemoveField = null, ExtractionConditionKind? RemoveKind = null);

internal sealed record ClothingSearchIntentResult(ClothingIntent Intent, ClothingSearchEdit[] Edits, bool Reset = false, bool AllProducts = false,
    ClothingSearchSort? Sort = null, string? ResetEvidence = null, string? SortEvidence = null);

internal sealed record ClothingSearchExtractionResult(ClothingSearchIntentResult? Intent, int? MaxOutputTokens, int? ContextWindowTokens);
