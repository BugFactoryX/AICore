namespace IACore.LLMClients.Configurations;

public sealed class LlmConnectionOptions
{
    public const string SectionName = "LLMConnections";

    public string Id { get; set; } = string.Empty;
    public bool Enabled { get; set; }
    public string Provider { get; set; } = string.Empty;
    public required Uri Endpoint { get; set; }
    public string ModelId { get; set; } = string.Empty;
    public string ApiKey { get; set; } = string.Empty;
    public bool UseChatGPT { get; set; }
    public double? Temperature { get; set; }
    public int? MaxTokens { get; set; }
    public int? TimeoutSeconds { get; set; }
}
