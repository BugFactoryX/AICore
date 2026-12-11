namespace AICore.Contracts.Models;

public sealed record ChatRuntimeRevisionDto(string ModuleId, string ConnectionId, string Provider, string ModelId,
    bool UseChatGPT, double? Temperature, int? MaxTokens, int ProviderTimeoutSeconds)
{
    public string? PromptSha256 { get; init; }
    public ClothingCatalogRevisionDto? Catalog { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? ContextWindowTokens { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? PromptTemplateSha256 { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ChatBenchmarkPolicyDto? BenchmarkPolicy { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? CatalogSeedFingerprint { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? CatalogIndexName { get; init; }
}

public sealed record ChatBenchmarkPolicyDto(string ContextRevision, int ContextWindowTokens, int InputLimitTokens,
    int? MaxOutputTokens, string? PricingRevision, bool? Thinking);
