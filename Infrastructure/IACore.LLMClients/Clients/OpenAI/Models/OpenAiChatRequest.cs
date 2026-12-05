namespace IACore.LLMClients.Clients.OpenAI.Models;

internal sealed record OpenAiChatRequest(string Model, string Instructions, OpenAiInputMessage[] Input, bool Store, bool Stream);

internal sealed record OpenAiInputMessage(string Role, string Content);
