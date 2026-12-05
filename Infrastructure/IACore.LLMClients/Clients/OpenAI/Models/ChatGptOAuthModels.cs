using System.Text.Json.Serialization;

namespace IACore.LLMClients.Clients.OpenAI.Models;

internal sealed record ChatGptDiscovery(
    string Issuer,
    [property: JsonPropertyName("authorization_endpoint")] string AuthorizationEndpoint,
    [property: JsonPropertyName("token_endpoint")] string TokenEndpoint,
    [property: JsonPropertyName("revocation_endpoint")] string RevocationEndpoint,
    [property: JsonPropertyName("jwks_uri")] string JwksUri);

internal sealed record ChatGptTokenResponse(
    [property: JsonPropertyName("access_token")] string? AccessToken,
    [property: JsonPropertyName("refresh_token")] string? RefreshToken,
    [property: JsonPropertyName("id_token")] string? IdToken,
    [property: JsonPropertyName("token_type")] string? TokenType,
    [property: JsonPropertyName("expires_in")] int ExpiresIn,
    string? Scope,
    string? Error);

internal sealed record ChatGptCallbackResult(string? Code, string? ClientId, string? Error);
