using IACore.LLMClients.Clients.OpenAI.Models;

namespace IACore.LLMClients.Clients.OpenAI.Mappers;

internal static class ChatGptMapper
{
    public static ChatGptAccountDto ToDto(this ChatGptSession session)
    {
        return new ChatGptAccountDto(
            session.Registration?.Email,
            session.Registration is not null,
            session.Credentials is not null);
    }
}
