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
    string? Code,
    string? Refusal);

internal sealed record OpenAiStreamResponse(string? Status, OpenAiError? Error,
    [property: JsonPropertyName("incomplete_details")] OpenAiIncompleteDetails? IncompleteDetails);

internal sealed record OpenAiErrorResponse(OpenAiError? Error);

internal sealed record OpenAiError(string? Code, string? Type);

internal sealed record OpenAiIncompleteDetails(string? Reason);
