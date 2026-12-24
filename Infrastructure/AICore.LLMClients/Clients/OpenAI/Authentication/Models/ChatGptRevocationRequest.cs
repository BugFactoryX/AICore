namespace AICore.LLMClients.Clients.OpenAI.Authentication.Models;

internal sealed class ChatGptRevocationRequest(string clientId, string refreshToken)
{
    public FormUrlEncodedContent ToFormContent() => new(
    [
        new(ChatGptOAuthProtocol.Token, refreshToken),
        new(ChatGptOAuthProtocol.TokenTypeHint, ChatGptOAuthProtocol.RefreshToken),
        new(ChatGptOAuthProtocol.ClientId, clientId)
    ]);
}
