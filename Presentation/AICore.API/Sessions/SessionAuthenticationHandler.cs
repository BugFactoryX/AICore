namespace AICore.API.Sessions;

internal sealed class SessionAuthenticationHandler(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger,
    UrlEncoder encoder, LocalSessionHost sessions, IOptions<SessionsOptions> sessionOptions)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    public const string SchemeName = "LocalSession";
    public const string PolicyName = "SessionAccess";

    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        if (Context.Connection.RemoteIpAddress is not { } address || !IPAddress.IsLoopback(address)
            || (Request.Headers.TryGetValue(ApiEndpoints.SessionScopeHeader, out var scopes)
                && (scopes is not [var scope] || !string.Equals(scope, sessionOptions.Value.Scope.ToString(), StringComparison.Ordinal)))
            || Request.Headers.Authorization is not [var header]
            || !AuthenticationHeaderValue.TryParse(header, out var authorization)
            || !string.Equals(authorization.Scheme, "Bearer", StringComparison.OrdinalIgnoreCase)
            || !sessions.Accepts(authorization.Parameter))
        {
            return Task.FromResult(AuthenticateResult.NoResult());
        }

        var identity = new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, SchemeName)], SchemeName);
        return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), SchemeName)));
    }
}
