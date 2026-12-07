namespace AICore.LLMClients.Clients.OpenAI.Models;

public sealed record ChatGptAccountDto(string? Email, bool HasRegistration, bool IsSignedIn);
