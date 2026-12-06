namespace IACore.Contracts.Models.Extraction;

public sealed record ExtractionResponseDto(int Version, ExtractionConditionDto[] Conditions,
    string[] MatchedIds, ExtractionIssueDto[] Issues)
{
    public const int CurrentVersion = 1;
}
