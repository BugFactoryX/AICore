namespace AICore.LLMClients.Clients.OpenAI.Models;

internal sealed record ChatGptSession(
    string? HostId = null,
    ChatGptRegistration? Registration = null,
    ChatGptCredentials? Credentials = null,
    string? PendingClientId = null);

internal sealed record ChatGptRegistration(string ClientId, string Subject, string? Email);

internal sealed record ChatGptCredentials(
    string AccessToken,
    string RefreshToken,
    string IdToken,
    string Scope,
    DateTimeOffset ExpiresAt);
