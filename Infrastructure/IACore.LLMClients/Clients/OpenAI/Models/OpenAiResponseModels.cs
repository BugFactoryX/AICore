using System.Text.Json.Serialization;

namespace IACore.LLMClients.Clients.OpenAI.Models;

internal sealed record ChatGptModelCatalog(ChatGptModel[]? Models);

internal sealed record ChatGptModel(string Slug, [property: JsonPropertyName("display_name")] string? DisplayName, string Visibility);

internal sealed record OpenAiStreamEvent(string? Type, string? Delta);

internal sealed record OpenAiErrorResponse(OpenAiError? Error, string? Detail);

internal sealed record OpenAiError(string? Code, string? Param);
