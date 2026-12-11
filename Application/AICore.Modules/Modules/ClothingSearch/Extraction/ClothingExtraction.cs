namespace AICore.Modules.Modules.ClothingSearch.Extraction;

public sealed class ClothingExtraction(ILLMClient llmClient, LlmCallExecutor executor, ILogger<ClothingExtraction> logger)
{
    internal const string Command = "/extract ";
    private const int MaxConditions = 20;
    private const int MaxResponseLength = 8192;
    private static readonly string PromptPath = Path.Combine(AppContext.BaseDirectory, "Modules", "ClothingSearch", "Prompts",
        "clothing-search.system-prompt.md");
    private static readonly JsonSerializerOptions ModelJson = new(JsonSerializerOptions.Strict)
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters =
        {
            new JsonStringEnumConverter<ClothingIntent>(JsonNamingPolicy.CamelCase, allowIntegerValues: false),
            new JsonStringEnumConverter<ExtractionConditionKind>(JsonNamingPolicy.CamelCase, allowIntegerValues: false)
        }
    };

    internal static async Task<string> ReadPromptAsync(CancellationToken cancellationToken)
    {
        var prompt = (await File.ReadAllTextAsync(PromptPath, cancellationToken)).TrimEnd();
        if (prompt.Length == 0)
        {
            throw new InvalidOperationException("The Clothing Search system prompt is empty.");
        }

        return prompt;
    }

    internal async Task<ClothingExtractionResult> ExtractAsync(string input, string prompt, SessionTurnContext? context,
        CancellationToken cancellationToken)
    {
        logger.LogDebug("Requesting clothing intent and conditions.");
        var execution = await executor.ExecuteAsync(llmClient, new LlmRequestDto(input, prompt), context, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        var result = ReadResult(execution.Response.Text);
        logger.LogInformation("Clothing intent {Intent} with {ConditionCount} conditions and issue {IssueCode}.",
            result.Intent, result.Conditions.Length, result.Issue);
        return new ClothingExtractionResult(result, execution.History, execution.MaxOutputTokens, execution.ContextWindowTokens);
    }

    private static ClothingIntentResult ReadResult(string response)
    {
        if (response.Length > MaxResponseLength)
        {
            return new(ClothingIntent.Clarification, [], Issue: ExtractionIssueCode.ResponseLimit);
        }

        try
        {
            var result = JsonSerializer.Deserialize<ClothingIntentResult>(response, ModelJson);
            var valid = result switch
            {
                { Intent: ClothingIntent.Conversation or ClothingIntent.Clarification, Conditions.Length: 0, AllProducts: false } =>
                    true,
                { Intent: ClothingIntent.ProductSearch, Conditions.Length: > 0 and <= MaxConditions, AllProducts: false } => true,
                { Intent: ClothingIntent.ProductSearch, Conditions.Length: 0, AllProducts: true } => true,
                _ => false
            };
            return valid && result is not null
                ? result : new(ClothingIntent.Clarification, [], Issue: ExtractionIssueCode.InvalidExtractionEnvelope);
        }
        catch (JsonException)
        {
            return new(ClothingIntent.Clarification, [], Issue: ExtractionIssueCode.InvalidJson);
        }
    }
}

internal sealed record ClothingExtractionResult(ClothingIntentResult Intent, LlmMessageDto[] History, int? MaxOutputTokens, int? ContextWindowTokens);
