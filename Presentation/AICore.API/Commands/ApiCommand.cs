namespace AICore.API.Commands;

internal readonly record struct ApiCommand(ApiCommandKind Kind, CatalogSeedProfile? Catalog = null, bool Benchmark = false)
{
    private const string Login = "--chatgpt-login";
    private const string Logout = "--chatgpt-logout";
    private const string Models = "--chatgpt-models";
    private const string Consent = "--consent";
    private const string DifferentAccount = "--different-account";
    private const string RetiredImport = "--import-clothing-catalog";
    private const string BenchmarkCatalog = "--benchmark-catalog";
    private const string CatalogTarget = "--catalog";
    private const string PrepareCatalog = "--prepare-catalog";

    public static ApiCommand Parse(string[] arguments) => arguments switch
    {
        [Login] => new(ApiCommandKind.ChatGptLogin),
        [Login, Consent] => new(ApiCommandKind.ChatGptConsent),
        [Login, DifferentAccount] => new(ApiCommandKind.ChatGptDifferentAccount),
        [Logout] => new(ApiCommandKind.ChatGptLogout),
        [Models] => new(ApiCommandKind.ChatGptModels),
        [BenchmarkCatalog, nameof(CatalogSeedProfile.Legacy)] => new(ApiCommandKind.Serve, CatalogSeedProfile.Legacy, Benchmark: true),
        [BenchmarkCatalog, nameof(CatalogSeedProfile.Benchmark)] => new(ApiCommandKind.Serve, CatalogSeedProfile.Benchmark, Benchmark: true),
        [CatalogTarget, nameof(CatalogSeedProfile.Development)] => new(ApiCommandKind.Serve, CatalogSeedProfile.Development),
        [PrepareCatalog, nameof(CatalogSeedProfile.Development)] => new(ApiCommandKind.PrepareCatalog, CatalogSeedProfile.Development),
        [PrepareCatalog, nameof(CatalogSeedProfile.Benchmark)] => new(ApiCommandKind.PrepareCatalog, CatalogSeedProfile.Benchmark),
        [BenchmarkCatalog or CatalogTarget or PrepareCatalog, ..] => new(ApiCommandKind.InvalidCatalog),
        [RetiredImport, ..] => new(ApiCommandKind.RetiredCatalogImport),
        [Login or Logout or Models or Consent or DifferentAccount, ..] => new(ApiCommandKind.InvalidChatGpt),
        _ => new(ApiCommandKind.Serve)
    };

    public string? GetUsage() => Kind switch
    {
        ApiCommandKind.InvalidCatalog =>
            "Use --benchmark-catalog Legacy|Benchmark, --catalog Development, or --prepare-catalog Development|Benchmark.",
        ApiCommandKind.InvalidChatGpt => Messages.Get(LocalizationKeys.ChatGptCommandUsage, Login, Consent, DifferentAccount, Logout, Models),
        ApiCommandKind.RetiredCatalogImport => Messages.Get(LocalizationKeys.CatalogImportRetired, RetiredImport),
        _ => null
    };
}
