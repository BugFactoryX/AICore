namespace AICore.Modules.Features.Chat;

public sealed class ChatFeature(ILogger<ChatFeature> logger)
{
    public async Task<ChatResponseDto> ExecuteAsync(ChatRequestDto request, IChatModule module, CancellationToken cancellationToken)
    {
        var prompt = request.ToModel();
        logger.LogDebug("Chat feature is dispatching the module {ModuleId}.", module.Id);
        return await module.ExecuteAsync(prompt, cancellationToken);
    }
}
