namespace AICore.Configurations;

public sealed class SessionTariffOptions
{
    public const string SectionName = "Tariff";

    public required string Revision { get; init; }
    public required Uri Source { get; init; }
    public required string Currency { get; init; }
    public int MaxInputTokens { get; init; }
    public long InputMicrosPerMillion { get; init; }
    public long CachedInputMicrosPerMillion { get; init; }
    public long CacheWriteMicrosPerMillion { get; init; }
    public long OutputMicrosPerMillion { get; init; }
}
