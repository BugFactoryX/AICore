namespace AICore.LLMClients.Clients.OpenAI.Authentication.Mappers;

internal static class ChatGptAccountMapper
{
    public static ChatGptAccountDto ToDto(this ChatGptSession session)
    {
        return new ChatGptAccountDto(
            session.Registration?.Email,
            session.Registration is not null,
            session.Credentials is not null);
    }
}
