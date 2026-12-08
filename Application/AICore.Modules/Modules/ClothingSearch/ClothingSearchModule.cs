namespace AICore.Modules.Modules.ClothingSearch;

public sealed class ClothingSearchModule(ClothingExtraction extraction, ClothingSearchPlugin plugin, ILogger<ClothingSearchModule> logger,
    string helpMessage, string clarifySearchMessage, string noProductsMessage, string resultsHeading) : IChatModule
{
    public const string ModuleId = "ClothingSearch";
    private const int MaxInputLength = 2048;
    private const string ResultsLabel = "TALÁLAT:";
    private const string NoResults = "NINCS";

    public string Id => ModuleId;

    public async Task<ChatResponseDto> ExecuteAsync(ChatPrompt prompt, CancellationToken cancellationToken)
    {
        var structured = prompt.Text.StartsWith(ClothingExtraction.Command, StringComparison.Ordinal);
        var input = structured ? prompt.Text[ClothingExtraction.Command.Length..] : prompt.Text;
        if (string.IsNullOrWhiteSpace(input) || input.Length > MaxInputLength)
        {
            return new ChatResponseDto(string.Empty) { ErrorCode = ChatErrorCode.InvalidPrompt };
        }

        var intent = await extraction.ExtractAsync(input, cancellationToken);
        logger.LogDebug("Clothing module routed intent {Intent} (structured response: {Structured}).", intent.Intent, structured);
        if (intent.Intent != ClothingIntent.ProductSearch)
        {
            if (structured)
            {
                return ToStructuredResponse(new(ExtractionResponseDto.CurrentVersion, [], [],
                    [new(intent.Issue ?? ExtractionIssueCode.UncertainIntent)]));
            }

            return new ChatResponseDto(intent.Intent == ClothingIntent.Conversation ? helpMessage : clarifySearchMessage);
        }

        var result = await plugin.SearchAsync(input, intent, cancellationToken);
        if (structured)
        {
            return ToStructuredResponse(result.Extraction);
        }

        if (result.Extraction.Issues.Any(issue => issue is not
            { IssueCode: ExtractionIssueCode.UnsupportedCondition, Kind: ExtractionConditionKind.Required, Field: not null }))
        {
            return new ChatResponseDto(clarifySearchMessage);
        }

        if (result.Products.Count == 0)
        {
            return new ChatResponseDto($"{noProductsMessage}\n{ResultsLabel} {NoResults}");
        }

        var details = result.Products.Select(product =>
            $"- {product.ProductId} · {product.Brand} {product.Audience} {product.ProductType} · {product.Color} · {product.Size}");
        var ids = string.Join(", ", result.Extraction.MatchedIds);
        return new ChatResponseDto($"{resultsHeading}\n{string.Join('\n', details)}\n{ResultsLabel} {ids}");
    }

    private static ChatResponseDto ToStructuredResponse(ExtractionResponseDto result) =>
        new(JsonSerializer.Serialize(result, JsonSerializerOptions.Web));
}
