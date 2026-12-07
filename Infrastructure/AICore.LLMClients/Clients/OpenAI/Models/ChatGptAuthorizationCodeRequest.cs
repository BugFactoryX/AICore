namespace AICore.LLMClients.Clients.OpenAI.Models;

internal sealed class ChatGptAuthorizationCodeRequest(string clientId, string code, string verifier, Uri redirectUri, string resource)
{
    public FormUrlEncodedContent ToFormContent() => new(
    [
        new("grant_type", "authorization_code"),
        new("client_id", clientId),
        new("code", code),
        new("code_verifier", verifier),
        new("redirect_uri", redirectUri.AbsoluteUri),
        new("resource", resource)
    ]);
}
