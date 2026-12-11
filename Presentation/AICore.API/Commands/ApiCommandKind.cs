namespace AICore.API.Commands;

internal enum ApiCommandKind
{
    Serve,
    ChatGptLogin,
    ChatGptConsent,
    ChatGptDifferentAccount,
    ChatGptLogout,
    ChatGptModels,
    InvalidChatGpt,
    RetiredCatalogImport
}
