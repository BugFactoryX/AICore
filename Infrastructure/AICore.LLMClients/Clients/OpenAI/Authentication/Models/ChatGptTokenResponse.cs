namespace AICore.LLMClients.Clients.OpenAI.Authentication.Models;

internal sealed record ChatGptTokenResponse(
    [property: JsonPropertyName(ChatGptOAuthProtocol.AccessToken)] string? AccessToken,
    [property: JsonPropertyName(ChatGptOAuthProtocol.RefreshToken)] string? RefreshToken,
    [property: JsonPropertyName(ChatGptOAuthProtocol.IdToken)] string? IdToken,
    [property: JsonPropertyName(ChatGptOAuthProtocol.TokenType)] string? TokenType,
    [property: JsonPropertyName(ChatGptOAuthProtocol.ExpiresIn)] int ExpiresIn,
    string? Scope,
    string? Error);
