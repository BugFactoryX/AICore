namespace AICore.Modules.Modules.ClothingSearch;

public sealed class ClothingSearchModule(ClothingExtraction extraction, ClothingSearchPlugin plugin, ILogger<ClothingSearchModule> logger,
    ChatRuntimeRevisionDto runtimeSettings, string helpMessage, string clarifySearchMessage, string noProductsMessage, string resultsHeading,
    SessionService? sessions = null, ClothingSearchLabels? advancedLabels = null) : IChatModule
{
    public const string ModuleId = "ClothingSearch";
    public const string ContextPolicyRevision = "validated-criteria/1";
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
            var prompt = await ClothingExtraction.ReadPromptAsync(cancellationToken, plugin.UsesAdvancedCatalog);
            var catalog = await plugin.GetCatalogRevisionAsync(cancellationToken);
            var revision = CreateRevision(prompt, catalog);
            if (revision?.BenchmarkPolicy is not null)
            {
                revision = revision with { CatalogSeedFingerprint = await plugin.GetBenchmarkFingerprintAsync(cancellationToken) };
            }

            return module with { RuntimeRevision = revision };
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

        if (plugin.UsesAdvancedCatalog)
        {
            return await ExecuteAdvancedAsync(input, structured, context, cancellationToken);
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
                    [new(intent.Issue ?? ExtractionIssueCode.UncertainIntent)])) with
                { RuntimeRevision = revision };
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

    private async Task<ChatResponseDto> ExecuteAdvancedAsync(string input, bool structured, SessionTurnContext? context,
        CancellationToken cancellationToken)
    {
        var labels = advancedLabels ?? throw new InvalidOperationException("Advanced clothing search labels are missing.");
        var previous = context is null ? null : (sessions ?? throw new InvalidOperationException("Session storage is missing."))
            .GetLatestClothingSearch(context.Turn, cancellationToken);
        try
        {
            if (string.Equals(input.Trim(), ClothingSearchPageDto.NextPageCommand, StringComparison.OrdinalIgnoreCase))
            {
                if (previous is not { HasNextPage: true })
                {
                    return new ChatResponseDto(labels.PageUnavailable) { ClothingSearchOutcome = ClothingSearchOutcome.PageUnavailable };
                }

                var next = await plugin.NextPageAsync(previous, cancellationToken);
                return RenderPage(next, labels, structured, canContinue: true, revision: null);
            }

            var catalog = previous is null ? null : await plugin.GetCatalogRevisionAsync(cancellationToken);
            if (previous is not null && previous.CatalogRevision.IndexUuid != catalog?.IndexUuid)
            {
                previous = null;
            }

            var template = await ClothingExtraction.ReadPromptAsync(cancellationToken, advanced: true);
            var prompt = ClothingExtraction.AppendValidatedCriteria(template, previous?.Criteria);
            var extracted = await extraction.ExtractAdvancedAsync(input, prompt, context, cancellationToken);
            var templateHash = HashPrompt(template);
            if (extracted.Intent is not { Intent: ClothingIntent.ProductSearch } intent)
            {
                var outcome = extracted.Intent switch
                {
                    { Intent: ClothingIntent.Conversation, Edits.Length: 0 } => ClothingSearchOutcome.Conversation,
                    { Intent: ClothingIntent.Clarification, Edits.Length: 0 } => ClothingSearchOutcome.Clarification,
                    _ => (ClothingSearchOutcome?)null
                };
                return await CreateAdvancedMessageAsync(outcome == ClothingSearchOutcome.Conversation ? helpMessage : clarifySearchMessage,
                    outcome, extracted, prompt, templateHash, catalog, cancellationToken);
            }

            if (previous is not null && !intent.Reset && !intent.AllProducts && context is { } active && sessions is { } sessionService
                && sessionService.GetTurn(active.Turn.SessionId, active.Turn.RequestId, cancellationToken).Receipt.HistoryId != active.Turn.HistoryId)
            {
                return await CreateAdvancedMessageAsync(labels.CriteriaRejected, ClothingSearchOutcome.InvalidCriteria,
                    extracted, prompt, templateHash, catalog, cancellationToken);
            }

            var page = await plugin.SearchAdvancedAsync(input, intent, previous?.Criteria, catalog, cancellationToken);
            return page is null ? await CreateAdvancedMessageAsync(labels.CriteriaRejected, ClothingSearchOutcome.InvalidCriteria,
                    extracted, prompt, templateHash, catalog, cancellationToken)
                : RenderPage(page, labels, structured, context is not null,
                    CreateRevision(prompt, page.CatalogRevision, extracted.MaxOutputTokens, extracted.ContextWindowTokens, templateHash));
        }
        catch (ClothingCatalogChangedException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return new ChatResponseDto(labels.PageStale) { ClothingSearchOutcome = ClothingSearchOutcome.StalePage };
        }
    }

    private async Task<ChatResponseDto> CreateAdvancedMessageAsync(string message, ClothingSearchOutcome? outcome,
        ClothingSearchExtractionResult extractionResult, string prompt, string templateHash, ClothingCatalogRevisionDto? catalog,
        CancellationToken cancellationToken)
    {
        if (catalog is null && runtimeSettings.BenchmarkPolicy is not null)
        {
            catalog = await plugin.GetCatalogRevisionAsync(cancellationToken);
        }

        return new ChatResponseDto(message)
        {
            ClothingSearchOutcome = outcome,
            RuntimeRevision = CreateRevision(prompt, catalog, extractionResult.MaxOutputTokens, extractionResult.ContextWindowTokens, templateHash)
        };
    }

    private ChatResponseDto RenderPage(ClothingSearchPageDto page, ClothingSearchLabels labels, bool structured, bool canContinue,
        ChatRuntimeRevisionDto? revision)
    {
        if (structured)
        {
            return new ChatResponseDto(JsonSerializer.Serialize(page, JsonSerializerOptions.Web)) { ClothingSearch = page, RuntimeRevision = revision };
        }

        var culture = CultureInfo.CurrentCulture;
        var details = new StringBuilder();
        details.AppendLine(page.Products.Length == 0 ? noProductsMessage : resultsHeading);
        details.AppendLine(string.Format(culture, labels.Summary, page.Total, page.Offset / page.PageSize + 1));
        foreach (var product in page.Products)
        {
            details.Append("- ").Append(product.ProductName).Append(" · ").Append(product.Brand).Append(" · ")
                .AppendLine(string.Format(culture, labels.Rating, product.Rating, product.ReviewCount));
            foreach (var variant in product.Variants)
            {
                var stock = variant.Availability ? string.Format(culture, labels.InStock, variant.StockQuantity) : labels.OutOfStock;
                details.Append("  ").Append(variant.Color).Append(" · ").Append(variant.Size).Append(" · ")
                    .Append(variant.Price.ToString("0.##", culture)).Append(' ').Append(variant.Currency);
                if (variant.IsOnSale)
                {
                    details.Append(" · ").Append(string.Format(culture, labels.Sale, variant.OriginalPrice, variant.Currency));
                }

                details.Append(" · ").AppendLine(stock);
            }
        }

        if (canContinue && page.HasNextPage)
        {
            details.AppendLine(labels.NextPage);
        }

        return new ChatResponseDto(details.ToString().TrimEnd()) { ClothingSearch = page, RuntimeRevision = revision };
    }

    private ChatRuntimeRevisionDto? CreateRevision(string prompt, ClothingCatalogRevisionDto? catalog, int? maxOutputTokens = null,
        int? contextWindowTokens = null, string? templateHash = null) =>
        catalog is null ? null : runtimeSettings with
        {
            PromptSha256 = HashPrompt(prompt),
            PromptTemplateSha256 = templateHash,
            MaxTokens = maxOutputTokens ?? runtimeSettings.MaxTokens,
            ContextWindowTokens = contextWindowTokens,
            Catalog = catalog
        };

    private static string HashPrompt(string prompt) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(prompt)));

    private static ChatResponseDto ToStructuredResponse(ExtractionResponseDto result) =>
        new(JsonSerializer.Serialize(result, JsonSerializerOptions.Web));
}

public sealed record ClothingSearchLabels(string Summary, string Rating, string InStock, string OutOfStock, string Sale, string NextPage,
    string PageUnavailable, string PageStale, string CriteriaRejected);
