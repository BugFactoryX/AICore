namespace AICore.LLMClients.Clients.OpenAI.Authentication.Models;

internal sealed class ChatGptAuthorizationCodeRequest(string clientId, string code, string verifier, Uri redirectUri)
{
    public FormUrlEncodedContent ToFormContent() => new(
    [
        new(ChatGptOAuthProtocol.GrantType, ChatGptOAuthProtocol.AuthorizationCode),
        new(ChatGptOAuthProtocol.ClientId, clientId),
        new(ChatGptOAuthProtocol.Code, code),
        new(ChatGptOAuthProtocol.CodeVerifier, verifier),
        new(ChatGptOAuthProtocol.RedirectUri, redirectUri.AbsoluteUri),
        new(ChatGptOAuthProtocol.ResourceParameter, ChatGptOAuthProtocol.Resource)
    ]);
}
