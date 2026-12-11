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
    [property: JsonPropertyName("incomplete_details")] OpenAiIncompleteDetails? IncompleteDetails,
    string? Model, OpenAiUsage? Usage);

internal sealed record OpenAiUsage([property: JsonPropertyName("input_tokens")] int? Input,
    [property: JsonPropertyName("output_tokens")] int? Output,
    [property: JsonPropertyName("total_tokens")] int? Total,
    [property: JsonPropertyName("input_tokens_details")] OpenAiInputUsage? InputDetails,
    [property: JsonPropertyName("output_tokens_details")] OpenAiOutputUsage? OutputDetails);

internal sealed record OpenAiInputUsage([property: JsonPropertyName("cached_tokens")] int? Cached,
    [property: JsonPropertyName("cache_write_tokens")] int? CacheWrite);

internal sealed record OpenAiOutputUsage([property: JsonPropertyName("reasoning_tokens")] int? Reasoning);

internal sealed record OpenAiErrorResponse(OpenAiError? Error);

internal sealed record OpenAiError(string? Code, string? Type);

internal sealed record OpenAiIncompleteDetails(string? Reason);
