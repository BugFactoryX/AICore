namespace AICore.API.Commands;

internal enum ApiCommandKind
{
    Serve,
    ImportCatalog,
    ChatGptLogin,
    ChatGptConsent,
    ChatGptDifferentAccount,
    ChatGptLogout,
    ChatGptModels,
    InvalidCatalog,
    InvalidChatGpt
}
