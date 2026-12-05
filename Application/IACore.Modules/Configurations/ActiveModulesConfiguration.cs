namespace IACore.Modules.Configurations;

public sealed record ActiveModulesConfiguration
{
    public const string SectionName = "ActiveModules";

    public ActiveModuleConfiguration[] Chat { get; init; } = [];
}
