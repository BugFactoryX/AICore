namespace AICore.Modules.Abstractions;

public interface IChatModule
{
    string Id { get; }

    Task<ActiveModuleDto> DescribeAsync(CancellationToken cancellationToken);
    Task<ChatResponseDto> ExecuteAsync(ChatPrompt prompt, CancellationToken cancellationToken);
}
