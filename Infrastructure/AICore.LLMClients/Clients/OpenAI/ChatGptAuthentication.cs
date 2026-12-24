namespace AICore.LLMClients.Clients.OpenAI;

public sealed class ChatGptAuthentication : IDisposable
{
    private const int MaxAuthorizationAttempts = 2;
    private const int MaxRevocationAttempts = 2;
    private const int RandomValueBytes = 32;
    private const int ServerErrorStatusStart = 500;

    public static readonly TimeSpan HttpTimeout = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan SignInTimeout = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan FinalizationTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan RefreshMargin = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan IdentityClockSkew = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan RevocationRetryDelay = TimeSpan.FromMilliseconds(500);

    private readonly HttpClient _httpClient;
    private readonly ChatGptSessionStore _store;
    private readonly Action<Uri> _openBrowser;

    public ChatGptAuthentication(HttpClient httpClient, string sessionDirectory)
        : this(httpClient, new ChatGptSessionStore(sessionDirectory), OpenBrowser)
    {
    }

    internal ChatGptAuthentication(HttpClient httpClient, ChatGptSessionStore store, Action<Uri> openBrowser)
    {
        _httpClient = httpClient;
        _store = store;
        _openBrowser = openBrowser;
    }

    public async Task<ChatGptAccountDto> GetAccountAsync(CancellationToken cancellationToken)
    {
        using var sessionLock = await _store.AcquireAsync(cancellationToken);
        var session = await _store.ReadAsync(cancellationToken);
        return session.ToDto();
    }

    public Task<ChatGptAccountDto> SignInAsync(bool useDifferentAccount, CancellationToken cancellationToken)
    {
        return SignInAsync(useDifferentAccount, requestPlanConsent: false, cancellationToken);
    }

    public async Task<ChatGptAccountDto> SignInAsync(bool useDifferentAccount, bool requestPlanConsent,
        CancellationToken cancellationToken)
    {
        using var sessionLock = await _store.AcquireAsync(cancellationToken);
        var session = await _store.ReadAsync(cancellationToken);
        if (session.Credentials is not null)
        {
            throw new ChatGptAuthenticationException(ChatGptAuthenticationError.AlreadySignedIn);
        }

        var hostId = session.HostId;
        if (hostId is null)
        {
            hostId = $"urn:uuid:{Guid.NewGuid():D}";
            session = session with { HostId = hostId };
            await _store.SaveAsync(session, cancellationToken);
        }

        using var signInDeadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        signInDeadline.CancelAfter(SignInTimeout);
        try
        {
            var (identity, tokens) = await AuthorizeAsync(hostId, session, useDifferentAccount, requestPlanConsent, signInDeadline.Token);
            var scope = tokens.Scope;
            var credentials = ChatGptOAuthProtocol.HasPlanPermission(scope) ? CreateCredentials(tokens, scope) : null;
            session = session with { Registration = identity, PendingClientId = null, Credentials = credentials };
            await SaveFinalizedSessionAsync(session);
            cancellationToken.ThrowIfCancellationRequested();
            if (credentials is null)
            {
                throw new ChatGptAuthenticationException(ChatGptAuthenticationError.ConsentRequired);
            }

            return session.ToDto();
        }
        catch (OperationCanceledException exception) when (!cancellationToken.IsCancellationRequested
            && (signInDeadline.IsCancellationRequested || exception.InnerException is TimeoutException))
        {
            throw new TimeoutException("ChatGPT sign-in timed out.", exception);
        }
    }

    public async Task<ChatGptSignOutDto> SignOutAsync(CancellationToken cancellationToken)
    {
        using var sessionLock = await _store.AcquireAsync(cancellationToken);
        var session = await _store.ReadAsync(cancellationToken);
        if (session.Credentials is null || session.Registration is null)
        {
            return new ChatGptSignOutDto(true);
        }

        bool confirmed;
        try
        {
            confirmed = await RevokeAsync(session.Registration.ClientId, session.Credentials.RefreshToken, cancellationToken);
        }
        finally
        {
            await SaveFinalizedSessionAsync(session with { Credentials = null });
        }

        cancellationToken.ThrowIfCancellationRequested();
        return new ChatGptSignOutDto(confirmed);
    }

    public void Dispose() => _httpClient.Dispose();

    internal async Task<string> GetAccessTokenAsync(CancellationToken cancellationToken)
    {
        using var sessionLock = await _store.AcquireAsync(cancellationToken);
        var session = await _store.ReadAsync(cancellationToken);
        if (session.Credentials is null || session.Registration is null)
        {
            throw new ChatGptAuthenticationException(ChatGptAuthenticationError.SignInRequired);
        }

        if (session.Credentials.ExpiresAt > DateTimeOffset.UtcNow.Add(RefreshMargin))
        {
            return session.Credentials.AccessToken;
        }

        using var exchange = new CancellationTokenSource();
        using var finalization = new CancellationTokenSource();
        try
        {
            var discovery = await GetDiscoveryAsync(cancellationToken);
            using var request = new HttpRequestMessage(HttpMethod.Post, discovery.TokenEndpoint)
            {
                Content = new ChatGptRefreshTokenRequest(session.Registration.ClientId, session.Credentials.RefreshToken).ToFormContent()
            };
            cancellationToken.ThrowIfCancellationRequested();
            // The token may rotate before headers arrive. Preserve a bounded window for both exchange and local save.
            exchange.CancelAfter(HttpTimeout);
            using var response = await _httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, exchange.Token);
            finalization.CancelAfter(FinalizationTimeout);
            var tokens = await ReadTokensAsync(response, finalization.Token, refresh: true);
            var scope = tokens.Scope ?? session.Credentials.Scope;
            var credentials = !IsUnusableRefreshToken(tokens.Error) && ChatGptOAuthProtocol.HasPlanPermission(scope)
                ? CreateCredentials(tokens, scope, session.Credentials)
                : null;
            await _store.SaveAsync(session with { Credentials = credentials }, finalization.Token);
            cancellationToken.ThrowIfCancellationRequested();

            return credentials?.AccessToken
                ?? throw new ChatGptAuthenticationException(ChatGptAuthenticationError.SessionExpired);
        }
        catch (OperationCanceledException exception) when (exchange.IsCancellationRequested || finalization.IsCancellationRequested
            || exception.InnerException is TimeoutException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            throw new TimeoutException("The ChatGPT token refresh timed out.", exception);
        }
    }

    private async Task<(ChatGptRegistration Identity, ChatGptTokenResponse Tokens)> AuthorizeAsync(string hostId,
        ChatGptSession session, bool useDifferentAccount, bool requestPlanConsent, CancellationToken cancellationToken)
    {
        var discovery = await GetDiscoveryAsync(cancellationToken);
        var registration = useDifferentAccount ? null : session.Registration;
        var clientId = useDifferentAccount ? null : session.PendingClientId ?? registration?.ClientId;
        if (!string.Equals(registration?.ClientId, clientId, StringComparison.Ordinal))
        {
            registration = null;
        }

        for (var attempt = 0; attempt < MaxAuthorizationAttempts; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var state = Base64UrlEncoder.Encode(RandomNumberGenerator.GetBytes(RandomValueBytes));
            var nonce = Base64UrlEncoder.Encode(RandomNumberGenerator.GetBytes(RandomValueBytes));
            var verifier = Base64UrlEncoder.Encode(RandomNumberGenerator.GetBytes(RandomValueBytes));
            using var callback = new ChatGptLoopback();
            var authorizationUrl = BuildAuthorizationUrl(discovery, hostId, clientId, registration?.Email,
                callback.RedirectUri, state, nonce, verifier, requestPlanConsent && registration is not null);
            _openBrowser(authorizationUrl);

            var result = await callback.WaitAsync(state, cancellationToken);
            if (!string.IsNullOrEmpty(result.Error))
            {
                cancellationToken.ThrowIfCancellationRequested();
                throw new ChatGptAuthenticationException(ChatGptAuthenticationError.AuthorizationDeclined);
            }

            clientId ??= result.ClientId;
            if (string.IsNullOrWhiteSpace(result.Code) || string.IsNullOrWhiteSpace(clientId) || clientId == ChatGptOAuthProtocol.DynamicClientId
                || (result.ClientId is not null && !string.Equals(result.ClientId, clientId, StringComparison.Ordinal)))
            {
                cancellationToken.ThrowIfCancellationRequested();
                throw new InvalidOperationException("The ChatGPT callback did not return the expected client identifier.");
            }

            if (registration is null && !string.Equals(session.PendingClientId, clientId, StringComparison.Ordinal))
            {
                session = session with { PendingClientId = clientId };
                await SaveFinalizedSessionAsync(session);
            }

            cancellationToken.ThrowIfCancellationRequested();
            using var form = new ChatGptAuthorizationCodeRequest(clientId, result.Code, verifier, callback.RedirectUri).ToFormContent();
            using var response = await _httpClient.PostAsync(discovery.TokenEndpoint, form, cancellationToken);
            var tokens = await ReadTokensAsync(response, cancellationToken);
            if (tokens.Error == ChatGptOAuthProtocol.InvalidGrant)
            {
                continue;
            }

            var identity = await ValidateIdentityAsync(discovery, tokens.IdToken, clientId, nonce, cancellationToken);
            if (registration is not null && !string.Equals(registration.Subject, identity.Subject, StringComparison.Ordinal))
            {
                throw new InvalidOperationException("The OAuth identity differs from the selected ChatGPT account.");
            }

            return (identity, tokens);
        }

        cancellationToken.ThrowIfCancellationRequested();
        throw new ChatGptAuthenticationException(ChatGptAuthenticationError.AuthorizationExpired);
    }

    private async Task SaveFinalizedSessionAsync(ChatGptSession session)
    {
        // Keep local state consistent after a callback, token exchange, or revocation has taken effect.
        using var finalization = new CancellationTokenSource(FinalizationTimeout);
        try
        {
            await _store.SaveAsync(session, finalization.Token);
        }
        catch (OperationCanceledException exception) when (finalization.IsCancellationRequested)
        {
            throw new TimeoutException("Saving the ChatGPT session timed out.", exception);
        }
    }

    private static ChatGptCredentials CreateCredentials(ChatGptTokenResponse tokens, string scope, ChatGptCredentials? previous = null)
    {
        var idToken = previous?.IdToken ?? tokens.IdToken;
        if (string.IsNullOrWhiteSpace(tokens.AccessToken)
            || string.IsNullOrWhiteSpace(tokens.RefreshToken)
            || string.IsNullOrWhiteSpace(idToken)
            || !string.Equals(tokens.TokenType, LlmWireValues.BearerScheme, StringComparison.OrdinalIgnoreCase)
            || tokens.ExpiresIn <= 0)
        {
            throw new InvalidOperationException("The OpenAI OAuth token response was incomplete.");
        }

        return new ChatGptCredentials(tokens.AccessToken, tokens.RefreshToken, idToken, scope,
            DateTimeOffset.UtcNow.AddSeconds(tokens.ExpiresIn));
    }

    private async Task<ChatGptDiscoveryDocument> GetDiscoveryAsync(CancellationToken cancellationToken)
    {
        ChatGptDiscoveryDocument? discovery;
        try
        {
            discovery = await _httpClient.GetFromJsonAsync<ChatGptDiscoveryDocument>(
                ChatGptOAuthProtocol.DiscoveryUrl, ChatGptOAuthProtocol.ResponseOptions, cancellationToken);
        }
        catch (JsonException)
        {
            throw new InvalidOperationException("The OpenAI discovery document is invalid.");
        }

        if (discovery is null || discovery.Issuer != ChatGptOAuthProtocol.Issuer || !IsOpenAiAuthEndpoint(discovery.AuthorizationEndpoint)
            || !IsOpenAiAuthEndpoint(discovery.TokenEndpoint) || !IsOpenAiAuthEndpoint(discovery.RevocationEndpoint)
            || !IsOpenAiAuthEndpoint(discovery.JwksUri))
        {
            throw new InvalidOperationException("The OpenAI discovery document is invalid.");
        }

        return discovery;
    }

    private static async Task<ChatGptTokenResponse> ReadTokensAsync(HttpResponseMessage response, CancellationToken cancellationToken,
        bool refresh = false)
    {
        if (response.IsSuccessStatusCode)
        {
            try
            {
                var tokens = await response.Content.ReadFromJsonAsync<ChatGptTokenResponse>(
                    ChatGptOAuthProtocol.ResponseOptions, cancellationToken);
                if (tokens is null || tokens.Error is not null)
                {
                    throw new InvalidOperationException("OpenAI returned an invalid OAuth token response.");
                }

                return tokens;
            }
            catch (JsonException)
            {
                throw new InvalidOperationException("OpenAI returned an invalid OAuth token response.");
            }
        }

        if (response.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.Unauthorized)
        {
            try
            {
                var error = await response.Content.ReadFromJsonAsync<ChatGptTokenResponse>(ChatGptOAuthProtocol.ResponseOptions, cancellationToken);
                if (error is not null && (error.Error == ChatGptOAuthProtocol.InvalidGrant || (refresh && IsUnusableRefreshToken(error.Error))))
                {
                    return error;
                }
            }
            catch (JsonException)
            {
                // The status code also covers non-JSON OAuth errors.
            }
        }

        response.EnsureSuccessStatusCode();
        throw new InvalidOperationException("The OpenAI OAuth token request failed.");
    }

    private static bool IsUnusableRefreshToken(string? error) => error is ChatGptOAuthProtocol.InvalidGrant or ChatGptOAuthProtocol.InvalidRefreshToken
        or ChatGptOAuthProtocol.TokenExpired or ChatGptOAuthProtocol.RefreshTokenExpired or ChatGptOAuthProtocol.RefreshTokenInvalidated or ChatGptOAuthProtocol.RefreshTokenReused;

    private async Task<ChatGptRegistration> ValidateIdentityAsync(
        ChatGptDiscoveryDocument discovery, string? idToken, string clientId, string nonce, CancellationToken cancellationToken)
    {
        var handler = new JsonWebTokenHandler();
        if (string.IsNullOrWhiteSpace(idToken) || !handler.CanReadToken(idToken))
        {
            throw new InvalidOperationException("OpenAI did not return a valid identity token.");
        }

        var keys = new JsonWebKeySet(await _httpClient.GetStringAsync(discovery.JwksUri, cancellationToken));
        cancellationToken.ThrowIfCancellationRequested();
        var result = await handler.ValidateTokenAsync(idToken, new TokenValidationParameters
        {
            ValidIssuer = discovery.Issuer,
            ValidAudience = clientId,
            IgnoreTrailingSlashWhenValidatingAudience = false,
            IssuerSigningKeys = keys.GetSigningKeys(),
            ValidateIssuerSigningKey = true,
            ValidAlgorithms = [SecurityAlgorithms.RsaSha256],
            TryAllIssuerSigningKeys = false,
            ClockSkew = IdentityClockSkew
        });

        cancellationToken.ThrowIfCancellationRequested();
        if (!result.IsValid || result.SecurityToken is not JsonWebToken token
            || string.IsNullOrWhiteSpace(token.Kid) || string.IsNullOrWhiteSpace(token.Subject)
            || !token.TryGetPayloadValue<long>(ChatGptOAuthProtocol.IssuedAt, out _)
            || !token.TryGetPayloadValue<string>(ChatGptOAuthProtocol.Nonce, out var returnedNonce) || returnedNonce != nonce
            || (token.Audiences.Skip(1).Any() && (!token.TryGetPayloadValue<string>(ChatGptOAuthProtocol.AuthorizedParty, out var presenter) || presenter != clientId)))
        {
            throw new InvalidOperationException("The OpenAI identity token could not be verified.");
        }

        token.TryGetPayloadValue<string>(ChatGptOAuthProtocol.Email, out var email);
        return new ChatGptRegistration(clientId, token.Subject, email);
    }

    private async Task<bool> RevokeAsync(string clientId, string refreshToken, CancellationToken cancellationToken)
    {
        for (var attempt = 0; attempt < MaxRevocationAttempts; attempt++)
        {
            if (attempt != 0)
            {
                await Task.Delay(RevocationRetryDelay, cancellationToken);
            }

            try
            {
                var discovery = await GetDiscoveryAsync(cancellationToken);
                using var form = new ChatGptRevocationRequest(clientId, refreshToken).ToFormContent();
                using var response = await _httpClient.PostAsync(discovery.RevocationEndpoint, form, cancellationToken);
                if ((int)response.StatusCode < ServerErrorStatusStart)
                {
                    return response.StatusCode == HttpStatusCode.OK;
                }
            }
            catch (HttpRequestException)
            {
                // Revocation is idempotent, including when a previous response was lost.
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                // Retry a timed-out request within the bounded revocation attempts.
            }
            catch (Exception exception) when (exception is JsonException or InvalidOperationException)
            {
                return false;
            }
        }

        return false;
    }

    private static Uri BuildAuthorizationUrl(ChatGptDiscoveryDocument discovery, string hostId, string? clientId, string? loginHint,
        Uri redirectUri, string state, string nonce, string verifier, bool requestPlanConsent)
    {
        var query = HttpUtility.ParseQueryString(string.Empty);
        query[ChatGptOAuthProtocol.ClientId] = clientId ?? ChatGptOAuthProtocol.DynamicClientId;
        query[ChatGptOAuthProtocol.HostId] = hostId;
        query[ChatGptOAuthProtocol.RedirectUri] = redirectUri.AbsoluteUri;
        query[ChatGptOAuthProtocol.ResponseType] = ChatGptOAuthProtocol.Code;
        query[ChatGptOAuthProtocol.Scope] = ChatGptOAuthProtocol.RequestedScope;
        query[ChatGptOAuthProtocol.ResourceParameter] = ChatGptOAuthProtocol.Resource;
        query[ChatGptOAuthProtocol.State] = state;
        query[ChatGptOAuthProtocol.Nonce] = nonce;
        query[ChatGptOAuthProtocol.CodeChallengeMethod] = ChatGptOAuthProtocol.ChallengeMethod;
        query[ChatGptOAuthProtocol.CodeChallenge] = Base64UrlEncoder.Encode(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));

        if (clientId is null)
        {
            query[ChatGptOAuthProtocol.AgentNameHint] = ChatGptOAuthProtocol.AgentName;
        }
        if (requestPlanConsent)
        {
            query[ChatGptOAuthProtocol.Prompt] = ChatGptOAuthProtocol.Consent;
        }

        if (!string.IsNullOrWhiteSpace(loginHint))
        {
            query[ChatGptOAuthProtocol.LoginHint] = loginHint;
        }

        return new UriBuilder(discovery.AuthorizationEndpoint) { Query = query.ToString() }.Uri;
    }

    private static bool IsOpenAiAuthEndpoint(string? address)
    {
        return Uri.TryCreate(address, UriKind.Absolute, out var uri)
            && uri.Scheme == Uri.UriSchemeHttps && uri.IdnHost == ChatGptOAuthProtocol.IssuerHost && uri.IsDefaultPort
            && uri.UserInfo.Length == 0 && uri.Query.Length == 0 && uri.Fragment.Length == 0;
    }

    private static void OpenBrowser(Uri uri)
    {
        try
        {
            using var browser = Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true });
        }
        catch (Win32Exception)
        {
            throw new ChatGptAuthenticationException(ChatGptAuthenticationError.BrowserUnavailable);
        }
    }
}
