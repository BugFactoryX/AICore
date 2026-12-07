namespace AICore.Modules.Configurations;

public sealed class ActiveModulesOptions
{
    public const string SectionName = "ActiveModules";

    public List<ActiveModuleOptions> Chat { get; set; } = [];
}
