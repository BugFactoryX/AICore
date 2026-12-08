namespace AICore.Modules.Orchestration;

public sealed class PromptOrchestrator(IReadOnlyList<IChatModule> modules, ILogger<PromptOrchestrator> logger)
{
    public async Task<ChatResponseDto> ExecuteAsync(ChatRequestDto request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var module = request.ModuleId is null && modules.Count == 1
            ? modules[0]
            : modules.FirstOrDefault(candidate => string.Equals(candidate.Id, request.ModuleId, StringComparison.OrdinalIgnoreCase));
        if (module is null)
        {
            logger.LogInformation("Chat module selection rejected the request.");
            return new ChatResponseDto(string.Empty) { ErrorCode = ChatErrorCode.InvalidModule };
        }

        logger.LogInformation("Dispatching chat for module {ModuleId}.", module.Id);
        return await module.ExecuteAsync(new ChatPrompt(request.Prompt), cancellationToken);
    }
}
