namespace AICore.API.Commands;

internal readonly record struct ApiCommand(ApiCommandKind Kind, string? CatalogPath = null)
{
    private const string Import = "--import-clothing-catalog";
    private const string Login = "--chatgpt-login";
    private const string Logout = "--chatgpt-logout";
    private const string Models = "--chatgpt-models";
    private const string Consent = "--consent";
    private const string DifferentAccount = "--different-account";

    public static ApiCommand Parse(string[] arguments) => arguments switch
    {
        [Import, var path] when !string.IsNullOrWhiteSpace(path) => new(ApiCommandKind.ImportCatalog, path),
        [Import, ..] => new(ApiCommandKind.InvalidCatalog),
        [Login] => new(ApiCommandKind.ChatGptLogin),
        [Login, Consent] => new(ApiCommandKind.ChatGptConsent),
        [Login, DifferentAccount] => new(ApiCommandKind.ChatGptDifferentAccount),
        [Logout] => new(ApiCommandKind.ChatGptLogout),
        [Models] => new(ApiCommandKind.ChatGptModels),
        [Login or Logout or Models or Consent or DifferentAccount, ..] => new(ApiCommandKind.InvalidChatGpt),
        _ => new(ApiCommandKind.Serve)
    };

    public string? GetUsage() => Kind switch
    {
        ApiCommandKind.InvalidCatalog => Messages.Get(LocalizationKeys.CatalogCommandUsage, Import),
        ApiCommandKind.InvalidChatGpt => Messages.Get(LocalizationKeys.ChatGptCommandUsage, Login, Consent, DifferentAccount, Logout, Models),
        _ => null
    };
}
