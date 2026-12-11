namespace AICore.Contracts.Models;

public sealed record ActiveModuleDto(string ModuleId, string Provider, string ModelId)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ChatRuntimeRevisionDto? RuntimeRevision { get; init; }
}
