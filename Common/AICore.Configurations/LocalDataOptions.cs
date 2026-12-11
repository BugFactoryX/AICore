namespace AICore.Configurations;

public sealed class LocalDataOptions
{
    public const string SectionName = "LocalData";

    public string RootPath { get; set; } = string.Empty;
}
