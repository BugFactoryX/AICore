namespace AICore.LLMClients.Clients.OpenAI.Authentication;

internal static class ChatGptOAuthProtocol
{
    public const string Resource = "https://api.openai.com/v1";
    public const string IssuerHost = "auth.openai.com";
    public const string Issuer = "https://" + IssuerHost;
    public const string DiscoveryUrl = Issuer + "/.well-known/openid-configuration";
    public const string DynamicClientId = "dynamic_agent_client";
    public const string ChallengeMethod = "S256";
    public const string Consent = "consent";
    public const string AgentName = "AICore";
    public const string DirectAccessScope = "chatgpt.tokens.use.direct";
    public const string ResourceScope = "resource.invoke";
    public const string RequestedScope = "openid profile email offline_access " + ResourceScope + " " + DirectAccessScope;

    public const string GrantType = "grant_type";
    public const string AuthorizationCode = "authorization_code";
    public const string ClientId = "client_id";
    public const string Code = "code";
    public const string CodeVerifier = "code_verifier";
    public const string RedirectUri = "redirect_uri";
    public const string ResourceParameter = "resource";
    public const string RefreshToken = "refresh_token";
    public const string Token = "token";
    public const string TokenTypeHint = "token_type_hint";
    public const string HostId = "ext_agent_host_id";
    public const string ResponseType = "response_type";
    public const string Scope = "scope";
    public const string State = "state";
    public const string Nonce = "nonce";
    public const string CodeChallengeMethod = "code_challenge_method";
    public const string CodeChallenge = "code_challenge";
    public const string AgentNameHint = "agent_name_hint";
    public const string Prompt = "prompt";
    public const string LoginHint = "login_hint";
    public const string Error = "error";
    public const string InvalidGrant = "invalid_grant";
    public const string InvalidRefreshToken = "invalid_refresh_token";
    public const string TokenExpired = "token_expired";
    public const string RefreshTokenExpired = "refresh_token_expired";
    public const string RefreshTokenInvalidated = "refresh_token_invalidated";
    public const string RefreshTokenReused = "refresh_token_reused";
    public const string AuthorizationEndpoint = "authorization_endpoint";
    public const string TokenEndpoint = "token_endpoint";
    public const string RevocationEndpoint = "revocation_endpoint";
    public const string JwksUri = "jwks_uri";
    public const string AccessToken = "access_token";
    public const string IdToken = "id_token";
    public const string TokenType = "token_type";
    public const string ExpiresIn = "expires_in";
    public const string IssuedAt = "iat";
    public const string AuthorizedParty = "azp";
    public const string Email = "email";

    public static JsonSerializerOptions ResponseOptions { get; } = new(JsonSerializerDefaults.Web)
    {
        AllowDuplicateProperties = false
    };

    public static bool HasPlanPermission([NotNullWhen(true)] string? scope)
    {
        if (scope is null)
        {
            return false;
        }

        var scopes = scope.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return Array.IndexOf(scopes, DirectAccessScope) >= 0
            && Array.IndexOf(scopes, ResourceScope) >= 0;
    }
}
