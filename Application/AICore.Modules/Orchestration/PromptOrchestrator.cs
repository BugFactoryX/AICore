namespace AICore.Modules.Orchestration;

public sealed class PromptOrchestrator(ChatFeature chatFeature, ActiveModuleOptions activeModule, Func<string, IChatModule> resolveModule,
    ILogger<PromptOrchestrator> logger)
{
    public Task<ChatResponseDto> ExecuteAsync(ChatRequestDto request, CancellationToken cancellationToken)
    {
        logger.LogInformation("Dispatching chat for module {ModuleId} via connection {ConnectionId}.", activeModule.Id, activeModule.ConnectionId);
        return chatFeature.ExecuteAsync(request, resolveModule(activeModule.Id), cancellationToken);
    }
}
