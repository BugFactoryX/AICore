namespace AICore.API.Commands;

internal enum ApiCommandKind
{
    Serve,
    PrepareCatalog,
    InvalidCatalog,
    ChatGptLogin,
    ChatGptConsent,
    ChatGptDifferentAccount,
    ChatGptLogout,
    ChatGptModels,
    InvalidChatGpt,
    RetiredCatalogImport
}
