namespace IACore.LLMClients.Configurations;

public sealed record LlmConnectionConfiguration(string Id, bool Enabled, string Provider, Uri Endpoint, string ModelId,
    string AuthenticationType, double? Temperature = null, int? MaxTokens = null, int? TimeoutSeconds = null)
{
    public const string SectionName = "LLMConnections";
}
