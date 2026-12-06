namespace IACore.Contracts.Models.Extraction;

[method: JsonConstructor]
public sealed record ExtractionIssueDto(string Code, string? Field = null, ExtractionConditionKind? Kind = null, string? ActualValue = null)
{
    public ExtractionIssueDto(ExtractionIssueCode code, string? field = null, ExtractionConditionKind? kind = null, string? actualValue = null)
        : this(JsonNamingPolicy.CamelCase.ConvertName(code.ToString()), field, kind, actualValue)
    {
    }

    [JsonIgnore]
    public ExtractionIssueCode? IssueCode => Enum.TryParse<ExtractionIssueCode>(Code, ignoreCase: true, out var code)
        && Enum.IsDefined(code) && Code == JsonNamingPolicy.CamelCase.ConvertName(code.ToString()) ? code : null;
}
