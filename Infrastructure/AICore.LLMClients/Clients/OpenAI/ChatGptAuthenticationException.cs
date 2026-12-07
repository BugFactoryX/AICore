namespace AICore.LLMClients.Clients.OpenAI;

public sealed class ChatGptAuthenticationException(ChatGptAuthenticationError error) : InvalidOperationException(error.ToString())
{
    public ChatGptAuthenticationError Error { get; } = error;
}
