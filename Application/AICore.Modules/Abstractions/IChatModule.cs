namespace AICore.Modules.Abstractions;

public interface IChatModule
{
    string Id { get; }

    Task<ChatResponseDto> ExecuteAsync(ChatPrompt prompt, CancellationToken cancellationToken);
}
