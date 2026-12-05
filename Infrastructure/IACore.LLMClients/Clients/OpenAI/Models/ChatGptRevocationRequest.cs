namespace IACore.LLMClients.Clients.OpenAI.Models;

internal sealed class ChatGptRevocationRequest(string clientId, string refreshToken)
{
    public FormUrlEncodedContent ToFormContent() => new(
    [
        new("token", refreshToken),
        new("token_type_hint", "refresh_token"),
        new("client_id", clientId)
    ]);
}
