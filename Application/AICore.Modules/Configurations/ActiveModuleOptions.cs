namespace AICore.Modules.Configurations;

public sealed class ActiveModuleOptions
{
    public const string SectionName = "Chat";

    public string Id { get; set; } = string.Empty;
    public string ConnectionId { get; set; } = string.Empty;
}
