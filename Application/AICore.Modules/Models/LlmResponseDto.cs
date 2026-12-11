namespace AICore.Modules.Models;

public sealed record LlmResponseDto(string Text)
{
    public string? ModelId { get; init; }
    public ModelTokensDto? Usage { get; init; }
}
