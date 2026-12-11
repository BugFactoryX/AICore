namespace AICore.Configurations;

public sealed class SessionBudgetOptions
{
    public const string SectionName = "Budget";

    public long? MaxTokens { get; set; }
    public long? CostLimitMicros { get; set; }
    public string? Currency { get; set; }
    public long? BranchMaxTokens { get; set; }
    public long? BranchCostLimitMicros { get; set; }
}
