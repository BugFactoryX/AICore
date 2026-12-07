namespace AICore.Modules.Modules.ClothingSearch.Extraction;

internal sealed record ClothingRequestedCondition(ExtractionConditionKind Kind, string Field, string Value, string Evidence);
