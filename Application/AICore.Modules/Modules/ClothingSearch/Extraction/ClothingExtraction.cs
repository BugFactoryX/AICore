namespace AICore.Modules.Modules.ClothingSearch.Extraction;

public sealed class ClothingExtraction(ILLMClient llmClient, ILogger<ClothingExtraction> logger)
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

    internal async Task<ClothingIntentResult> ExtractAsync(string input, CancellationToken cancellationToken)
    {
        var prompt = (await File.ReadAllTextAsync(PromptPath, cancellationToken)).TrimEnd();
        if (prompt.Length == 0)
        {
            throw new InvalidOperationException("The Clothing Search system prompt is empty.");
        }

        logger.LogDebug("Requesting clothing intent and conditions.");
        var response = await llmClient.ChatAsync(new LlmRequestDto(input, prompt), cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        var result = ReadResult(response.Text);
        logger.LogInformation("Clothing intent {Intent} with {ConditionCount} conditions and issue {IssueCode}.",
            result.Intent, result.Conditions.Length, result.Issue);
        return result;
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
                { Intent: ClothingIntent.Conversation, Conditions.Length: 0, AllProducts: false, Reply: { } reply } =>
                    !string.IsNullOrWhiteSpace(reply),
                { Intent: ClothingIntent.ProductSearch, Conditions.Length: > 0 and <= MaxConditions, AllProducts: false, Reply: null } =>
                    true,
                { Intent: ClothingIntent.ProductSearch, Conditions.Length: 0, AllProducts: true, Reply: null } => true,
                { Intent: ClothingIntent.Clarification, Conditions.Length: 0, AllProducts: false, Reply: null } => true,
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
