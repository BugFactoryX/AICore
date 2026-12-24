namespace AICore.LLMClients.Clients.OpenAI.Authentication.Models;

internal sealed class ChatGptRefreshTokenRequest(string clientId, string refreshToken)
{
    public FormUrlEncodedContent ToFormContent() => new(
    [
        new(ChatGptOAuthProtocol.GrantType, ChatGptOAuthProtocol.RefreshToken),
        new(ChatGptOAuthProtocol.ClientId, clientId),
        new(ChatGptOAuthProtocol.RefreshToken, refreshToken),
        new(ChatGptOAuthProtocol.ResourceParameter, ChatGptOAuthProtocol.Resource)
    ]);
}
