namespace AICore.LLMClients.Clients.Ollama.Models;

internal sealed record OllamaChatResponse(OllamaChatMessage? Message, bool? Done);

internal sealed record OllamaChatMessage(string? Role = null, string? Content = null);
