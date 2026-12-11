namespace AICore.API.Commands;

internal readonly record struct ApiCommand(ApiCommandKind Kind)
{
    private const string Login = "--chatgpt-login";
    private const string Logout = "--chatgpt-logout";
    private const string Models = "--chatgpt-models";
    private const string Consent = "--consent";
    private const string DifferentAccount = "--different-account";
    private const string RetiredImport = "--import-clothing-catalog";

    public static ApiCommand Parse(string[] arguments) => arguments switch
    {
        [Login] => new(ApiCommandKind.ChatGptLogin),
        [Login, Consent] => new(ApiCommandKind.ChatGptConsent),
        [Login, DifferentAccount] => new(ApiCommandKind.ChatGptDifferentAccount),
        [Logout] => new(ApiCommandKind.ChatGptLogout),
        [Models] => new(ApiCommandKind.ChatGptModels),
        [RetiredImport, ..] => new(ApiCommandKind.RetiredCatalogImport),
        [Login or Logout or Models or Consent or DifferentAccount, ..] => new(ApiCommandKind.InvalidChatGpt),
        _ => new(ApiCommandKind.Serve)
    };

    public string? GetUsage() => Kind switch
    {
        ApiCommandKind.InvalidChatGpt => Messages.Get(LocalizationKeys.ChatGptCommandUsage, Login, Consent, DifferentAccount, Logout, Models),
        ApiCommandKind.RetiredCatalogImport => Messages.Get(LocalizationKeys.CatalogImportRetired, RetiredImport),
        _ => null
    };
}
