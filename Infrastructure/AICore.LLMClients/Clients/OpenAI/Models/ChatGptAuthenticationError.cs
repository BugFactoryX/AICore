namespace AICore.LLMClients.Clients.OpenAI.Models;

public enum ChatGptAuthenticationError
{
    AlreadySignedIn,
    ConsentRequired,
    SignInRequired,
    SessionExpired,
    AuthorizationDeclined,
    AuthorizationExpired,
    BrowserUnavailable
}
