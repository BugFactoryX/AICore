namespace IACore.Contracts.Models.Extraction;

public sealed record ExtractionConditionDto(ExtractionConditionKind Kind, string Field, string Value);
