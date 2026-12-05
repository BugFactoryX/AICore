namespace IACore.LLMClients.Clients.Ollama.Models;

internal sealed record OllamaChatResponse(OllamaChatMessage? Message);

internal sealed record OllamaChatMessage(string? Role = null, string? Content = null);
