namespace AICore.BusinessLogic.Features.Chat;

public sealed class ChatFeature(PromptOrchestrator orchestrator)
{
    public async Task<ChatResponseDto> ExecuteAsync(ChatRequestDto request, CancellationToken cancellationToken)
    {
        return await orchestrator.ExecuteAsync(request.ToModel(), cancellationToken);
    }
}
