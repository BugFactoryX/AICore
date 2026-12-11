namespace AICore.Modules.Abstractions;

public interface IChatModule
{
    string Id { get; }
    ChatRuntimeRevisionDto RuntimeSettings { get; }

    Task<ActiveModuleDto> DescribeAsync(CancellationToken cancellationToken);
    Task<ChatResponseDto> ExecuteAsync(ChatPrompt prompt, SessionTurnContext? context, CancellationToken cancellationToken);
}
