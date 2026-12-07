namespace AICore.Contracts.Models.Extraction;

[JsonConverter(typeof(JsonStringEnumConverter<ExtractionConditionKind>))]
public enum ExtractionConditionKind
{
    [JsonStringEnumMemberName("required")]
    Required,
    [JsonStringEnumMemberName("preferred")]
    Preferred,
    [JsonStringEnumMemberName("excluded")]
    Excluded
}
