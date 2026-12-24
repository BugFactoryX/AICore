namespace AICore.LLMClients.Clients.OpenAI.Authentication.Models;

internal sealed record ChatGptAuthorizationCallbackResult(string? Code, string? ClientId, string? Error);
