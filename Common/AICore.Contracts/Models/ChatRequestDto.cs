namespace AICore.Contracts.Models;

public sealed record ChatRequestDto(string Prompt)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ModuleId { get; init; }
}
