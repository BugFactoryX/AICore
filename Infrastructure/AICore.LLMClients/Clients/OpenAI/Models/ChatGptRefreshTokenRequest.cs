namespace AICore.LLMClients.Clients.OpenAI.Models;

internal sealed class ChatGptRefreshTokenRequest(string clientId, string refreshToken, string resource)
{
    public FormUrlEncodedContent ToFormContent() => new(
    [
        new("grant_type", "refresh_token"),
        new("client_id", clientId),
        new("refresh_token", refreshToken),
        new("resource", resource)
    ]);
}
