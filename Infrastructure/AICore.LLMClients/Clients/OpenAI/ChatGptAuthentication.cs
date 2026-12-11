namespace AICore.LLMClients.Clients.OpenAI;

public sealed class ChatGptAuthentication : IDisposable
{
    internal const string Resource = "https://api.openai.com/v1";
    private const string Issuer = "https://auth.openai.com";
    private const string DynamicClientId = "dynamic_agent_client";
    private const string RequestedScope = "openid profile email offline_access resource.invoke chatgpt.tokens.use.direct";

    public static readonly TimeSpan HttpTimeout = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan SignInTimeout = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan FinalizationTimeout = TimeSpan.FromSeconds(10);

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
            var credentials = HasPlanPermission(scope) ? CreateCredentials(tokens, scope) : null;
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

        if (session.Credentials.ExpiresAt > DateTimeOffset.UtcNow.AddMinutes(1))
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
                Content = new ChatGptRefreshTokenRequest(session.Registration.ClientId, session.Credentials.RefreshToken, Resource).ToFormContent()
            };
            cancellationToken.ThrowIfCancellationRequested();
            // The token may rotate before headers arrive. Preserve a bounded window for both exchange and local save.
            exchange.CancelAfter(HttpTimeout);
            using var response = await _httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, exchange.Token);
            finalization.CancelAfter(FinalizationTimeout);
            var tokens = await ReadTokensAsync(response, finalization.Token, refresh: true);
            var scope = tokens.Scope ?? session.Credentials.Scope;
            var credentials = !IsUnusableRefreshToken(tokens.Error) && HasPlanPermission(scope)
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

        for (var attempt = 0; attempt < 2; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var state = Base64UrlEncoder.Encode(RandomNumberGenerator.GetBytes(32));
            var nonce = Base64UrlEncoder.Encode(RandomNumberGenerator.GetBytes(32));
            var verifier = Base64UrlEncoder.Encode(RandomNumberGenerator.GetBytes(32));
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
            if (string.IsNullOrWhiteSpace(result.Code) || string.IsNullOrWhiteSpace(clientId) || clientId == DynamicClientId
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
            using var form = new ChatGptAuthorizationCodeRequest(clientId, result.Code, verifier, callback.RedirectUri, Resource).ToFormContent();
            using var response = await _httpClient.PostAsync(discovery.TokenEndpoint, form, cancellationToken);
            var tokens = await ReadTokensAsync(response, cancellationToken);
            if (tokens.Error == "invalid_grant")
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

    private static bool HasPlanPermission([NotNullWhen(true)] string? scope)
    {
        if (scope is null)
        {
            return false;
        }

        var scopes = scope.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return Array.IndexOf(scopes, "chatgpt.tokens.use.direct") >= 0
            && Array.IndexOf(scopes, "resource.invoke") >= 0;
    }

    private static ChatGptCredentials CreateCredentials(ChatGptTokenResponse tokens, string scope, ChatGptCredentials? previous = null)
    {
        var idToken = previous?.IdToken ?? tokens.IdToken;
        if (string.IsNullOrWhiteSpace(tokens.AccessToken)
            || string.IsNullOrWhiteSpace(tokens.RefreshToken)
            || string.IsNullOrWhiteSpace(idToken)
            || !string.Equals(tokens.TokenType, "Bearer", StringComparison.OrdinalIgnoreCase)
            || tokens.ExpiresIn <= 0)
        {
            throw new InvalidOperationException("The OpenAI OAuth token response was incomplete.");
        }

        return new ChatGptCredentials(tokens.AccessToken, tokens.RefreshToken, idToken, scope,
            DateTimeOffset.UtcNow.AddSeconds(tokens.ExpiresIn));
    }

    private async Task<ChatGptDiscovery> GetDiscoveryAsync(CancellationToken cancellationToken)
    {
        var discovery = await _httpClient.GetFromJsonAsync<ChatGptDiscovery>($"{Issuer}/.well-known/openid-configuration", cancellationToken);
        if (discovery is null || discovery.Issuer != Issuer || !IsOpenAiAuthEndpoint(discovery.AuthorizationEndpoint)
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
                return await response.Content.ReadFromJsonAsync<ChatGptTokenResponse>(cancellationToken)
                    ?? throw new InvalidOperationException("OpenAI returned an empty OAuth response.");
            }
            catch (JsonException exception)
            {
                throw new InvalidOperationException("OpenAI returned an invalid OAuth token response.", exception);
            }
        }

        if (response.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.Unauthorized)
        {
            try
            {
                var error = await response.Content.ReadFromJsonAsync<ChatGptTokenResponse>(cancellationToken);
                if (error is not null && (error.Error == "invalid_grant" || (refresh && IsUnusableRefreshToken(error.Error))))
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

    private static bool IsUnusableRefreshToken(string? error) => error is "invalid_grant" or "invalid_refresh_token"
        or "token_expired" or "refresh_token_expired" or "refresh_token_invalidated" or "refresh_token_reused";

    private async Task<ChatGptRegistration> ValidateIdentityAsync(
        ChatGptDiscovery discovery, string? idToken, string clientId, string nonce, CancellationToken cancellationToken)
    {
        var handler = new JsonWebTokenHandler();
        if (string.IsNullOrWhiteSpace(idToken) || !handler.CanReadToken(idToken))
        {
            throw new InvalidOperationException("OpenAI did not return a valid identity token.");
        }

        var keys = new JsonWebKeySet(await _httpClient.GetStringAsync(discovery.JwksUri, cancellationToken));
        var result = await handler.ValidateTokenAsync(idToken, new TokenValidationParameters
        {
            ValidIssuer = discovery.Issuer,
            ValidAudience = clientId,
            IgnoreTrailingSlashWhenValidatingAudience = false,
            IssuerSigningKeys = keys.GetSigningKeys(),
            ValidateIssuerSigningKey = true,
            ValidAlgorithms = [SecurityAlgorithms.RsaSha256],
            TryAllIssuerSigningKeys = false,
            ClockSkew = TimeSpan.FromSeconds(30)
        });

        if (!result.IsValid || result.SecurityToken is not JsonWebToken token
            || string.IsNullOrWhiteSpace(token.Kid) || string.IsNullOrWhiteSpace(token.Subject)
            || !token.TryGetPayloadValue<long>("iat", out _)
            || !token.TryGetPayloadValue<string>("nonce", out var returnedNonce) || returnedNonce != nonce
            || (token.Audiences.Skip(1).Any() && (!token.TryGetPayloadValue<string>("azp", out var presenter) || presenter != clientId)))
        {
            throw new InvalidOperationException("The OpenAI identity token could not be verified.");
        }

        token.TryGetPayloadValue<string>("email", out var email);
        return new ChatGptRegistration(clientId, token.Subject, email);
    }

    private async Task<bool> RevokeAsync(string clientId, string refreshToken, CancellationToken cancellationToken)
    {
        for (var attempt = 0; attempt < 2; attempt++)
        {
            if (attempt != 0)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(500), cancellationToken);
            }

            try
            {
                var discovery = await GetDiscoveryAsync(cancellationToken);
                using var form = new ChatGptRevocationRequest(clientId, refreshToken).ToFormContent();
                using var response = await _httpClient.PostAsync(discovery.RevocationEndpoint, form, cancellationToken);
                if ((int)response.StatusCode < 500)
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

    private static Uri BuildAuthorizationUrl(ChatGptDiscovery discovery, string hostId, string? clientId, string? loginHint,
        Uri redirectUri, string state, string nonce, string verifier, bool requestPlanConsent)
    {
        var query = HttpUtility.ParseQueryString(string.Empty);
        query["client_id"] = clientId ?? DynamicClientId;
        query["ext_agent_host_id"] = hostId;
        query["redirect_uri"] = redirectUri.AbsoluteUri;
        query["response_type"] = "code";
        query["scope"] = RequestedScope;
        query["resource"] = Resource;
        query["state"] = state;
        query["nonce"] = nonce;
        query["code_challenge_method"] = "S256";
        query["code_challenge"] = Base64UrlEncoder.Encode(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));

        if (clientId is null)
        {
            query["agent_name_hint"] = "AICore";
        }
        if (requestPlanConsent)
        {
            query["prompt"] = "consent";
        }

        if (!string.IsNullOrWhiteSpace(loginHint))
        {
            query["login_hint"] = loginHint;
        }

        return new UriBuilder(discovery.AuthorizationEndpoint) { Query = query.ToString() }.Uri;
    }

    private static bool IsOpenAiAuthEndpoint(string? address)
    {
        return Uri.TryCreate(address, UriKind.Absolute, out var uri)
            && uri.Scheme == "https" && uri.IdnHost == "auth.openai.com" && uri.IsDefaultPort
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
