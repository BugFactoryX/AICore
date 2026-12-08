namespace AICore.LLMClients.Clients.OpenAI.Models;

internal sealed record ChatGptModelCatalog(ChatGptModel[]? Models);

internal sealed record ChatGptModel(string Slug, [property: JsonPropertyName("display_name")] string? DisplayName, string Visibility);

internal sealed record OpenAiStreamEvent(
    string? Type,
    string? Delta,
    [property: JsonPropertyName("sequence_number")] int? SequenceNumber,
    [property: JsonPropertyName("item_id")] string? ItemId,
    [property: JsonPropertyName("output_index")] int? OutputIndex,
    [property: JsonPropertyName("content_index")] int? ContentIndex,
    OpenAiStreamResponse? Response,
    string? Code);

internal sealed record OpenAiStreamResponse(string? Status, OpenAiStreamError? Error,
    [property: JsonPropertyName("incomplete_details")] OpenAiIncompleteDetails? IncompleteDetails);

internal sealed record OpenAiStreamError(string? Code);

internal sealed record OpenAiIncompleteDetails(string? Reason);
