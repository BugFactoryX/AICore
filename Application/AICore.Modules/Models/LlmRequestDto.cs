namespace AICore.Modules.Models;

public sealed record LlmRequestDto(string UserPrompt, string SystemPrompt)
{
    public LlmMessageDto[] History { get; init; } = [];
    public int? ContextWindowTokens { get; init; }
    public int? MaxOutputTokens { get; init; }
}

public sealed record LlmMessageDto(HistoryEntryRole Role, string Text);
