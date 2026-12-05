using IACore.LLMClients.Clients.OpenAI.Models;

namespace IACore.LLMClients.Clients.OpenAI.Mappers;

internal static class OpenAiMapper
{
    public static ChatGptModelDto ToDto(this ChatGptModel model)
    {
        return new ChatGptModelDto(model.Slug, string.IsNullOrWhiteSpace(model.DisplayName) ? model.Slug : model.DisplayName);
    }
}
