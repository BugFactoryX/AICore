namespace IACore.Contracts.Models.Extraction;

public sealed record ExtractionIssueDto(string Code, string? Field = null,
    ExtractionConditionKind? Kind = null, string? ActualValue = null);
