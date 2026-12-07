namespace AICore.API.Startup;

public sealed class SentryExportOptions
{
    public const string SectionName = "Sentry";

    public bool Enabled { get; set; }
    public string Dsn { get; set; } = string.Empty;
}
