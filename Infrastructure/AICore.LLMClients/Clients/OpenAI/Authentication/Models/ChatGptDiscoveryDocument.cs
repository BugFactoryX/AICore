namespace AICore.LLMClients.Clients.OpenAI.Authentication.Models;

internal sealed record ChatGptDiscoveryDocument(
    string Issuer,
    [property: JsonPropertyName(ChatGptOAuthProtocol.AuthorizationEndpoint)] string AuthorizationEndpoint,
    [property: JsonPropertyName(ChatGptOAuthProtocol.TokenEndpoint)] string TokenEndpoint,
    [property: JsonPropertyName(ChatGptOAuthProtocol.RevocationEndpoint)] string RevocationEndpoint,
    [property: JsonPropertyName(ChatGptOAuthProtocol.JwksUri)] string JwksUri);
