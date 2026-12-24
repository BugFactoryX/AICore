namespace AICore.Tests.Providers;

[TestClass]
public sealed class ChatGptAuthenticationTests(TestContext context)
{
    private const string Discovery = """
        {
          "issuer": "https://auth.openai.com",
          "authorization_endpoint": "https://auth.openai.com/authorize",
          "token_endpoint": "https://auth.openai.com/token",
          "revocation_endpoint": "https://auth.openai.com/revoke",
          "jwks_uri": "https://auth.openai.com/keys"
        }
        """;
    private const string RotatedTokens = """
        {"access_token":"new-access","refresh_token":"new-refresh","token_type":"Bearer","expires_in":3600}
        """;
    private static readonly ChatGptSession ExpiredSession = new(
        "urn:uuid:00000000-0000-0000-0000-000000000001",
        new ChatGptRegistration("test-client", "test-subject", null),
        new ChatGptCredentials("old-access", "old-refresh", "test-id", "resource.invoke chatgpt.tokens.use.direct",
            DateTimeOffset.UnixEpoch));

    [TestMethod]
    public async Task CallbackRejectsAmbiguousParametersAndAcceptsAValidRetry()
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(context.CancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(15));
        using var callback = new ChatGptLoopback();
        using var client = new HttpClient(new HttpClientHandler { UseProxy = false, AllowAutoRedirect = false });
        var result = callback.WaitAsync("test-state", deadline.Token);
        foreach (var query in new[]
        {
            "state=test-state&state=test-state&code=a",
            "state=other&code=a",
            "state=test-state&code=a&CODE=b",
            "state=test-state&code=a&client_id=x&client_id=y",
            "state=test-state&error=denied&error=other",
            "state=test-state&code=a&error=denied",
            "state=test-state&code=",
            "state=test-state&code=a&scope=x&scope=y"
        })
        {
            using var invalid = await client.GetAsync(new Uri(callback.RedirectUri, "?" + query), deadline.Token);
            Assert.AreEqual(HttpStatusCode.BadRequest, invalid.StatusCode);
        }

        using var valid = await client.GetAsync(new Uri(callback.RedirectUri, "?state=test-state&code=a%2Bb"), deadline.Token);
        Assert.AreEqual(HttpStatusCode.OK, valid.StatusCode);
        Assert.AreEqual(new ChatGptAuthorizationCallbackResult("a+b", null, null), await result);
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task SignInVerifiesIdentityNonceBeforePersistingCredentials(bool validNonce)
    {
        using var data = new PrivateSessionTestData();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(context.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        using var browser = new HttpClient(new HttpClientHandler { UseProxy = false, AllowAutoRedirect = false });
        using var key = RSA.Create(2048);
        var provider = new OAuthEndpoint { IdentityKey = key, ValidNonce = validNonce };
        var store = new ChatGptSessionStore(data.Paths.ChatGptDirectory);
        Task<HttpResponseMessage>? callback = null;
        using var auth = new ChatGptAuthentication(new HttpClient(provider), store, uri =>
        {
            Assert.AreEqual("https://auth.openai.com/authorize", uri.GetLeftPart(UriPartial.Path));
            var query = HttpUtility.ParseQueryString(uri.Query);
            Assert.AreEqual("dynamic_agent_client", query["client_id"]);
            Assert.AreEqual("code", query["response_type"]);
            Assert.AreEqual("S256", query["code_challenge_method"]);
            Assert.AreEqual("https://api.openai.com/v1", query["resource"]);
            Assert.AreEqual("openid profile email offline_access resource.invoke chatgpt.tokens.use.direct", query["scope"]);
            provider.Nonce = query["nonce"];
            Assert.IsFalse(string.IsNullOrWhiteSpace(provider.Nonce));
            Assert.IsFalse(string.IsNullOrWhiteSpace(query["code_challenge"]));
            var redirect = new Uri(query["redirect_uri"]!);
            Assert.IsTrue(redirect.IsLoopback);
            var target = new Uri(redirect, $"?state={query["state"]}&code=test-code&client_id=test-client");
            callback = browser.GetAsync(target, timeout.Token);
        });

        if (validNonce)
        {
            var account = await auth.SignInAsync(false, timeout.Token);
            Assert.AreEqual(new ChatGptAccountDto(null, true, true), account);
            Assert.AreEqual("new-access", await auth.GetAccessTokenAsync(timeout.Token));
        }
        else
        {
            await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => auth.SignInAsync(false, timeout.Token));
            Assert.AreEqual(new ChatGptAccountDto(null, false, false), await auth.GetAccountAsync(timeout.Token));
        }

        Assert.IsNotNull(callback);
        using var response = await callback;
        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
    }

    [TestMethod]
    public async Task AuthorizationCodeFormPreservesWireValues()
    {
        var redirect = new Uri("http://127.0.0.1:12345/auth/callback");
        using var form = new ChatGptAuthorizationCodeRequest("client", "a+b", "verifier", redirect).ToFormContent();
        var values = HttpUtility.ParseQueryString(await form.ReadAsStringAsync(context.CancellationToken));
        Assert.AreEqual(6, values.Count);
        Assert.AreEqual("authorization_code", values["grant_type"]);
        Assert.AreEqual("client", values["client_id"]);
        Assert.AreEqual("a+b", values["code"]);
        Assert.AreEqual("verifier", values["code_verifier"]);
        Assert.AreEqual(redirect.AbsoluteUri, values["redirect_uri"]);
        Assert.AreEqual("https://api.openai.com/v1", values["resource"]);
    }

    [TestMethod]
    public async Task ConcurrentReadersRotateOnceAndRevokeTheNewToken()
    {
        using var data = new PrivateSessionTestData();
        var store = new ChatGptSessionStore(data.Paths.ChatGptDirectory);
        var token = context.CancellationToken;
        using (await store.AcquireAsync(token))
        {
            await store.SaveAsync(ExpiredSession, token);
        }

        var provider = new OAuthEndpoint();
        using var auth = new ChatGptAuthentication(new HttpClient(provider), data.Paths.ChatGptDirectory);
        var tokens = await Task.WhenAll(auth.GetAccessTokenAsync(token), auth.GetAccessTokenAsync(token));
        CollectionAssert.AreEqual(new[] { "new-access", "new-access" }, tokens);
        Assert.AreEqual(1, provider.RefreshCount);
        Assert.AreEqual(1, provider.DiscoveryCount);
        using (await store.AcquireAsync(token))
        {
            var refreshed = await store.ReadAsync(token);
            Assert.IsNotNull(refreshed.Credentials);
            Assert.AreEqual("new-refresh", refreshed.Credentials.RefreshToken);
            Assert.AreEqual(ExpiredSession.Credentials!.Scope, refreshed.Credentials.Scope);
            Assert.AreEqual(ExpiredSession.Credentials.IdToken, refreshed.Credentials.IdToken);
        }

        await auth.SignOutAsync(token);
        Assert.AreEqual(1, provider.RevocationCount);
        using (await store.AcquireAsync(token))
        {
            Assert.AreEqual(ExpiredSession with { Credentials = null }, await store.ReadAsync(token));
        }
    }

    [TestMethod]
    public async Task CancellationAfterExchangePreservesRotatedCredentials()
    {
        using var data = new PrivateSessionTestData();
        using var caller = CancellationTokenSource.CreateLinkedTokenSource(context.CancellationToken);
        var store = new ChatGptSessionStore(data.Paths.ChatGptDirectory);
        using (await store.AcquireAsync(context.CancellationToken))
        {
            await store.SaveAsync(ExpiredSession, context.CancellationToken);
        }

        var provider = new OAuthEndpoint { OnRefresh = caller.Cancel };
        using var auth = new ChatGptAuthentication(new HttpClient(provider), data.Paths.ChatGptDirectory);
        await Assert.ThrowsAsync<OperationCanceledException>(() => auth.GetAccessTokenAsync(caller.Token));
        Assert.AreEqual("new-access", await auth.GetAccessTokenAsync(context.CancellationToken));
        Assert.AreEqual(1, provider.RefreshCount);
    }

    [TestMethod]
    [DataRow("invalid_grant")]
    [DataRow("refresh_token_reused")]
    [DataRow("refresh_token_expired")]
    public async Task UnusableRefreshClearsCredentialsAndRetainsIdentity(string error)
    {
        using var data = new PrivateSessionTestData();
        var store = new ChatGptSessionStore(data.Paths.ChatGptDirectory);
        var token = context.CancellationToken;
        using (await store.AcquireAsync(token))
        {
            await store.SaveAsync(ExpiredSession, token);
        }

        var provider = new OAuthEndpoint { Status = HttpStatusCode.BadRequest, Reply = JsonSerializer.Serialize(new { error }) };
        using var auth = new ChatGptAuthentication(new HttpClient(provider), data.Paths.ChatGptDirectory);
        var failure = await Assert.ThrowsExactlyAsync<ChatGptAuthenticationException>(() => auth.GetAccessTokenAsync(token));
        Assert.AreEqual(ChatGptAuthenticationError.SessionExpired, failure.Error);
        using (await store.AcquireAsync(token))
        {
            Assert.AreEqual(ExpiredSession with { Credentials = null }, await store.ReadAsync(token));
        }
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task RejectsAmbiguousProviderPayloadBeforePersistingCredentials(bool badDiscovery)
    {
        using var data = new PrivateSessionTestData();
        var token = context.CancellationToken;
        var store = new ChatGptSessionStore(data.Paths.ChatGptDirectory);
        using (await store.AcquireAsync(token))
        {
            await store.SaveAsync(ExpiredSession, token);
        }

        var provider = new OAuthEndpoint
        {
            Metadata = badDiscovery ? Discovery.Replace("https://auth.openai.com/token", "https://invalid.example/token") : Discovery,
            Reply = """{"access_token":"first","access_token":"second","refresh_token":"new-refresh","token_type":"Bearer","expires_in":3600}"""
        };
        using var auth = new ChatGptAuthentication(new HttpClient(provider), data.Paths.ChatGptDirectory);
        var failure = await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => auth.GetAccessTokenAsync(token));
        Assert.IsNull(failure.InnerException);
        Assert.AreEqual(badDiscovery ? 0 : 1, provider.RefreshCount);
        using (await store.AcquireAsync(token))
        {
            Assert.AreEqual(ExpiredSession, await store.ReadAsync(token));
        }
    }

    private sealed class OAuthEndpoint : HttpMessageHandler
    {
        public string Metadata { get; init; } = Discovery;
        public string Reply { get; init; } = RotatedTokens;
        public HttpStatusCode Status { get; init; } = HttpStatusCode.OK;
        public Action? OnRefresh { get; init; }
        public RSA? IdentityKey { get; init; }
        public bool ValidNonce { get; init; }
        public string? Nonce { get; set; }
        public int RefreshCount { get; private set; }
        public int DiscoveryCount { get; private set; }
        public int RevocationCount { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Assert.IsNotNull(request.RequestUri);
            if (request.Method == HttpMethod.Get)
            {
                if (request.RequestUri.AbsoluteUri == "https://auth.openai.com/keys")
                {
                    Assert.IsNotNull(IdentityKey);
                    var publicKey = new RsaSecurityKey(IdentityKey.ExportParameters(false)) { KeyId = "test-key" };
                    var jwk = JsonWebKeyConverter.ConvertFromRSASecurityKey(publicKey);
                    return new HttpResponseMessage { Content = JsonContent.Create(new { keys = new[] { jwk } }) };
                }

                Assert.AreEqual("https://auth.openai.com/.well-known/openid-configuration", request.RequestUri.AbsoluteUri);
                DiscoveryCount++;
                return new HttpResponseMessage { Content = new StringContent(Metadata, Encoding.UTF8, "application/json") };
            }

            Assert.AreEqual(HttpMethod.Post, request.Method);
            Assert.IsNotNull(request.Content);
            Assert.AreEqual("application/x-www-form-urlencoded", request.Content.Headers.ContentType?.MediaType);
            var form = HttpUtility.ParseQueryString(await request.Content.ReadAsStringAsync(cancellationToken));
            Assert.AreEqual("test-client", form["client_id"]);
            if (request.RequestUri.AbsoluteUri == "https://auth.openai.com/revoke")
            {
                Assert.AreEqual(3, form.Count);
                Assert.AreEqual("new-refresh", form["token"]);
                Assert.AreEqual("refresh_token", form["token_type_hint"]);
                RevocationCount++;
                return new HttpResponseMessage(HttpStatusCode.OK);
            }

            Assert.AreEqual("https://auth.openai.com/token", request.RequestUri.AbsoluteUri);
            if (form["grant_type"] == "authorization_code")
            {
                Assert.AreEqual("test-code", form["code"]);
                Assert.IsFalse(string.IsNullOrWhiteSpace(form["code_verifier"]));
                return IssueTokens();
            }

            Assert.AreEqual(4, form.Count);
            Assert.AreEqual("refresh_token", form["grant_type"]);
            Assert.AreEqual("old-refresh", form["refresh_token"]);
            Assert.AreEqual("https://api.openai.com/v1", form["resource"]);
            RefreshCount++;
            OnRefresh?.Invoke();
            return new HttpResponseMessage(Status) { Content = new StringContent(Reply, Encoding.UTF8, "application/json") };
        }

        private HttpResponseMessage IssueTokens()
        {
            var signingKey = new RsaSecurityKey(IdentityKey!) { KeyId = "test-key" };
            var identity = new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
            {
                Issuer = "https://auth.openai.com",
                Audience = "test-client",
                Claims = new Dictionary<string, object>
                {
                    ["sub"] = "test-subject",
                    ["nonce"] = ValidNonce ? Nonce! : "different-nonce"
                },
                SigningCredentials = new SigningCredentials(signingKey, SecurityAlgorithms.RsaSha256),
                IssuedAt = DateTime.UtcNow,
                Expires = DateTime.UtcNow.AddMinutes(5)
            });
            return new HttpResponseMessage
            {
                Content = JsonContent.Create(new
                {
                    access_token = "new-access",
                    refresh_token = "new-refresh",
                    token_type = "Bearer",
                    expires_in = 3600,
                    id_token = identity,
                    scope = "resource.invoke chatgpt.tokens.use.direct"
                })
            };
        }
    }
}
