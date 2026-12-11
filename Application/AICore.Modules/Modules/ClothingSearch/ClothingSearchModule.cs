namespace AICore.Modules.Modules.ClothingSearch;

public sealed class ClothingSearchModule(ClothingExtraction extraction, ClothingSearchPlugin plugin, ILogger<ClothingSearchModule> logger,
    ChatRuntimeRevisionDto runtimeSettings, string helpMessage, string clarifySearchMessage, string noProductsMessage, string resultsHeading) : IChatModule
{
    public const string ModuleId = "ClothingSearch";
    private const int MaxInputLength = 2048;
    private const string ResultsLabel = "TALÁLAT:";
    private const string NoResults = "NINCS";
    private const string SessionInstructions = """
        Treat the final user message as the current request. Use preceding messages only to resolve references and carry forward
        compatible criteria the user still requests. Later user messages override earlier criteria. Copy evidence verbatim
        from the current or a preceding user message. Assistant messages do not provide evidence for filters.
        Set allProducts only if the current user message explicitly requests the entire catalog.
        """;

    public string Id => ModuleId;
    public ChatRuntimeRevisionDto RuntimeSettings => runtimeSettings;

    public async Task<ActiveModuleDto> DescribeAsync(CancellationToken cancellationToken)
    {
        var module = new ActiveModuleDto(runtimeSettings.ModuleId, runtimeSettings.Provider, runtimeSettings.ModelId);
        try
        {
            var prompt = await ClothingExtraction.ReadPromptAsync(cancellationToken);
            var catalog = await plugin.GetCatalogRevisionAsync(cancellationToken);
            return module with { RuntimeRevision = CreateRevision(prompt, catalog) };
        }
        catch (Exception exception) when (exception is HttpRequestException or TimeoutException or IOException or InvalidOperationException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            logger.LogWarning("Clothing search runtime revision is unavailable ({FailureType}).", exception.GetType().Name);
            return module;
        }
    }

    public async Task<ChatResponseDto> ExecuteAsync(ChatPrompt prompt, SessionTurnContext? context, CancellationToken cancellationToken)
    {
        var structured = prompt.Text.StartsWith(ClothingExtraction.Command, StringComparison.Ordinal);
        var input = structured ? prompt.Text[ClothingExtraction.Command.Length..] : prompt.Text;
        if (string.IsNullOrWhiteSpace(input) || input.Length > MaxInputLength)
        {
            return new ChatResponseDto(string.Empty) { ErrorCode = ChatErrorCode.InvalidPrompt };
        }

        var systemPrompt = await ClothingExtraction.ReadPromptAsync(cancellationToken);
        if (context is not null)
        {
            systemPrompt += "\n\n" + SessionInstructions;
        }

        var extracted = await extraction.ExtractAsync(input, systemPrompt, context, cancellationToken);
        var intent = extracted.Intent;
        logger.LogDebug("Clothing module routed intent {Intent} (structured response: {Structured}).", intent.Intent, structured);
        var catalog = await plugin.GetCatalogRevisionAsync(cancellationToken);
        var revision = CreateRevision(systemPrompt, catalog, extracted.MaxOutputTokens, extracted.ContextWindowTokens);
        if (intent.Intent != ClothingIntent.ProductSearch)
        {
            if (structured)
            {
                return ToStructuredResponse(new(ExtractionResponseDto.CurrentVersion, [], [],
                    [new(intent.Issue ?? ExtractionIssueCode.UncertainIntent)])) with { RuntimeRevision = revision };
            }

            return new ChatResponseDto(intent.Intent == ClothingIntent.Conversation ? helpMessage : clarifySearchMessage)
            {
                RuntimeRevision = revision
            };
        }

        var result = await plugin.SearchAsync(input, intent, extracted.History, cancellationToken);
        if (catalog != await plugin.GetCatalogRevisionAsync(cancellationToken))
        {
            throw new HttpRequestException("The clothing catalog changed during the request.");
        }

        if (structured)
        {
            return ToStructuredResponse(result.Extraction) with { RuntimeRevision = revision };
        }

        if (result.Extraction.Issues.Any(issue => issue is not
            { IssueCode: ExtractionIssueCode.UnsupportedCondition, Kind: ExtractionConditionKind.Required, Field: not null }))
        {
            return new ChatResponseDto(clarifySearchMessage) { RuntimeRevision = revision };
        }

        if (result.Products.Count == 0)
        {
            return new ChatResponseDto($"{noProductsMessage}\n{ResultsLabel} {NoResults}") { RuntimeRevision = revision };
        }

        var details = result.Products.Select(product =>
            $"- {product.ProductId} · {product.Brand} {product.Audience} {product.ProductType} · {product.Color} · {product.Size}");
        var ids = string.Join(", ", result.Extraction.MatchedIds);
        return new ChatResponseDto($"{resultsHeading}\n{string.Join('\n', details)}\n{ResultsLabel} {ids}") { RuntimeRevision = revision };
    }

    private ChatRuntimeRevisionDto? CreateRevision(string prompt, ClothingCatalogRevisionDto? catalog, int? maxOutputTokens = null,
        int? contextWindowTokens = null) =>
        catalog is null ? null : runtimeSettings with
        {
            PromptSha256 = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(prompt))),
            MaxTokens = maxOutputTokens ?? runtimeSettings.MaxTokens,
            ContextWindowTokens = contextWindowTokens,
            Catalog = catalog
        };

    private static ChatResponseDto ToStructuredResponse(ExtractionResponseDto result) =>
        new(JsonSerializer.Serialize(result, JsonSerializerOptions.Web));
}
