namespace AICore.BusinessLogic.Features.Chat.Mappers;

internal static class ChatMapper
{
    public static ChatPrompt ToModel(this ChatRequestDto request)
    {
        return new ChatPrompt(request.Prompt);
    }
}
