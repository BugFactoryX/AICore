namespace AICore.Modules.Modules.ClothingSearch;

public sealed class ClothingSearchModule(ILLMClient llmClient, IClothingProductSearch productSearch, string clarifySearchMessage) : IChatModule
{
    public const string ModuleId = "ClothingSearch";
    private const int MaxInputLength = 2048;
    private const string ResultsLabel = "TALÁLAT:";
    private const string NoResults = "NINCS";
    private static readonly JsonSerializerOptions WireOptions = new(JsonSerializerDefaults.Web);

    private static readonly string PromptPath = Path.Combine(
        AppContext.BaseDirectory, "Modules", "ClothingSearch", "Prompts", "clothing-search.system-prompt.md");

    private readonly string _noProductsMessage = "A fiktív katalógusban nincs megfelelő termék.";
    private readonly string _resultsHeading = "Fiktív katalógus találatai";

    public ClothingSearchModule(ILLMClient llmClient, IClothingProductSearch productSearch, string clarifySearchMessage,
        string noProductsMessage, string resultsHeading) : this(llmClient, productSearch, clarifySearchMessage)
    {
        _noProductsMessage = noProductsMessage;
        _resultsHeading = resultsHeading;
    }

    public string Id => ModuleId;

    public async Task<ChatResponseDto> ExecuteAsync(ChatPrompt prompt, CancellationToken cancellationToken)
    {
        var structured = prompt.Text.StartsWith(ClothingExtraction.Command, StringComparison.Ordinal);
        var input = structured ? prompt.Text[ClothingExtraction.Command.Length..] : prompt.Text;
        if (string.IsNullOrWhiteSpace(input) || input.Length > MaxInputLength)
        {
            return new ChatResponseDto(string.Empty) { ErrorCode = ChatErrorCode.InvalidPrompt };
        }

        var systemPrompt = (await File.ReadAllTextAsync(PromptPath, cancellationToken)).TrimEnd();
        if (string.IsNullOrWhiteSpace(systemPrompt))
        {
            throw new InvalidOperationException("The Clothing Search system prompt is empty.");
        }

        var facets = await productSearch.GetFacetsAsync(cancellationToken);
        var extraction = await ClothingExtraction.ExtractAsync(llmClient, input, systemPrompt, facets, cancellationToken);
        IReadOnlyList<ClothingProduct> products = extraction.Issues.Length == 0
            ? await productSearch.FindAsync(extraction.Conditions, cancellationToken)
            : [];
        if (structured)
        {
            extraction = extraction with { MatchedIds = products.Select(product => product.ProductId).ToArray() };
            return new ChatResponseDto(JsonSerializer.Serialize(extraction, WireOptions));
        }

        if (extraction.Issues.Any(issue => issue is not
            { IssueCode: ExtractionIssueCode.UnsupportedCondition, Kind: ExtractionConditionKind.Required, Field: not null }))
        {
            return new ChatResponseDto(clarifySearchMessage);
        }

        if (products.Count == 0)
        {
            return new ChatResponseDto($"{_noProductsMessage}\n{ResultsLabel} {NoResults}");
        }

        var details = products.Select(product =>
            $"- {product.ProductId} · {product.Brand} {product.Audience} {product.ProductType} · {product.Color} · {product.Size}");
        var ids = string.Join(", ", products.Select(product => product.ProductId));
        return new ChatResponseDto($"{_resultsHeading}\n{string.Join('\n', details)}\n{ResultsLabel} {ids}");
    }
}
