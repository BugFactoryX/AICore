namespace AICore.Configurations;

public sealed class SessionsOptions
{
    public const string SectionName = "Sessions";

    public bool Enabled { get; set; }
    public SessionDataScope Scope { get; set; } = SessionDataScope.Interactive;
    public int StorageTimeoutSeconds { get; set; } = 5;
    public int ContextLimitTokens { get; set; } = 16_384;
    public SessionBudgetOptions? Budget { get; set; }
    public List<SessionModelOptions> Models { get; set; } = [];
}

public enum SessionDataScope
{
    Interactive,
    Benchmark
}
