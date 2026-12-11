namespace AICore.Configurations;

public sealed class SessionModelOptions
{
    public const string SectionName = "Models";

    public required string ConnectionId { get; init; }
    public required string Provider { get; init; }
    public required string ModelId { get; init; }
    public int ContextWindowTokens { get; init; }
    public int MaxOutputTokens { get; init; }
    public SessionTariffOptions? Tariff { get; init; }
}
