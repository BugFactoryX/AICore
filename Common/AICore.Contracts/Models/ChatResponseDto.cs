namespace AICore.Contracts.Models;

public sealed record ChatResponseDto(string Text)
{
    public ChatErrorCode? ErrorCode { get; init; }
}
