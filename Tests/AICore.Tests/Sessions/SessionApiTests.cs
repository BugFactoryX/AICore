namespace AICore.Tests.Sessions;

[TestClass]
public sealed class SessionApiTests(TestContext context)
{
    private CancellationToken CancellationToken => context.CancellationToken;

    [TestMethod]
    public async Task PackagedSettingsStartTheApiWithoutExternalServices()
    {
        using var data = new PrivateSessionTestData();
        var settings = AppSettings.Load();
        using var lifetime = settings as IDisposable;
        using var backend = await ChatConfiguration.LoadAsync(CancellationToken);
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var address = new Uri($"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}/");
        listener.Stop();
        settings[ConfigurationPath.Combine(ApiOptions.SectionName, nameof(ApiOptions.BaseUrl))] = address.AbsoluteUri;
        settings[ConfigurationPath.Combine(LocalDataOptions.SectionName, nameof(LocalDataOptions.RootPath))] = data.Paths.RootPath;
        settings[ConfigurationPath.Combine(ElasticsearchOptions.SectionName, nameof(ElasticsearchOptions.Enabled))] = bool.FalseString;
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            ApplicationName = typeof(HealthController).Assembly.GetName().Name,
            ContentRootPath = AppContext.BaseDirectory
        });
        builder.Logging.ClearProviders();
        ServiceRegistration.Register(builder, settings, backend, ApiCommand.Parse([]));
        await using var app = builder.Build();
        app.MapOpenApi();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapControllers();
        app.MapHub<ChatHub>(ApiEndpoints.ChatHub);
        await app.StartAsync(CancellationToken);
        try
        {
            using var client = new HttpClient(new HttpClientHandler { UseProxy = false }) { BaseAddress = address };
            using var health = await client.GetAsync(ApiEndpoints.Health, CancellationToken);
            Assert.AreEqual(HttpStatusCode.OK, health.StatusCode);
            using var modules = await client.GetAsync(ApiEndpoints.ActiveModules, CancellationToken);
            Assert.AreEqual(HttpStatusCode.OK, modules.StatusCode);
            Assert.IsTrue(app.Services.GetRequiredService<IReadOnlyList<IChatModule>>().Any());
            using var openApi = await client.GetAsync("/openapi/v1.json", CancellationToken);
            Assert.AreEqual(HttpStatusCode.OK, openApi.StatusCode);
            using var document = JsonDocument.Parse(await openApi.Content.ReadAsByteArrayAsync(CancellationToken));
            var paths = document.RootElement.GetProperty("paths");
            Assert.IsTrue(paths.TryGetProperty(ApiEndpoints.Health, out _));
            Assert.IsTrue(paths.TryGetProperty(ApiEndpoints.ActiveModules, out _));
            Assert.IsTrue(paths.TryGetProperty(ApiEndpoints.Sessions, out _));
        }
        finally
        {
            await app.StopAsync();
        }
    }

    [TestMethod]
    public async Task FirstStartPublishesOnePrivateKeyAndPreservesExistingDatabaseWithMissingKey()
    {
        using var data = new PrivateSessionTestData();
        await Task.WhenAll(Enumerable.Range(0, 3).Select(_ => Task.Run(
            () => LocalSessionKey.Initialize(data.Paths, SessionDataScope.Interactive), CancellationToken)));

        var existing = LocalSessionKey.Read(data.Paths, SessionDataScope.Interactive);
        LocalSessionKey.Initialize(data.Paths, SessionDataScope.Interactive);
        CollectionAssert.AreEqual(existing, LocalSessionKey.Read(data.Paths, SessionDataScope.Interactive));
        Assert.HasCount(1, Directory.GetFiles(data.Paths.SecretsDirectory));
        if (!OperatingSystem.IsWindows())
        {
            Assert.AreEqual(UnixFileMode.UserRead | UnixFileMode.UserWrite,
                File.GetUnixFileMode(data.Paths.GetSessionClientKeyFile(SessionDataScope.Interactive)));
        }

        var database = data.Paths.GetSessionDatabaseFile(SessionDataScope.Benchmark);
        Directory.CreateDirectory(Path.GetDirectoryName(database)!);
        await File.WriteAllTextAsync(database, "unrelated existing benchmark data", CancellationToken);
        Assert.ThrowsExactly<InvalidDataException>(() => LocalSessionKey.Initialize(data.Paths, SessionDataScope.Benchmark));
        Assert.IsFalse(File.Exists(data.Paths.GetSessionClientKeyFile(SessionDataScope.Benchmark)));
        Assert.AreEqual("unrelated existing benchmark data", await File.ReadAllTextAsync(database, CancellationToken));
    }

    [TestMethod]
    public async Task AuthenticatedRestSupportsTheSessionLifecycle()
    {
        using var data = new PrivateSessionTestData();
        var key = data.CreateKey(SessionDataScope.Interactive);
        await using var app = BuildHost(data.Paths, SessionDataScope.Interactive, enabled: true);
        await app.StartAsync(CancellationToken);
        using var client = CreateClient(app);
        using var health = await client.GetAsync(ApiEndpoints.Health, CancellationToken);
        Assert.AreEqual(HttpStatusCode.OK, health.StatusCode);
        using var missing = await client.GetAsync(ApiEndpoints.Sessions, CancellationToken);
        Assert.AreEqual(HttpStatusCode.Unauthorized, missing.StatusCode);

        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Convert.ToHexString(RandomNumberGenerator.GetBytes(32)));
        var create = new CreateSessionRequestDto(Guid.NewGuid(), "REST lifecycle");
        using var denied = await client.PostAsJsonAsync(ApiEndpoints.Sessions, create, CancellationToken);
        Assert.AreEqual(HttpStatusCode.Unauthorized, denied.StatusCode);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", key);

        using var created = await client.PostAsJsonAsync(ApiEndpoints.Sessions, create, CancellationToken);
        Assert.AreEqual(HttpStatusCode.Created, created.StatusCode);
        Assert.IsTrue(created.Headers.CacheControl?.NoStore == true);
        var detail = await Read<SessionDetailDto>(created);
        var id = detail.Session.SessionId;
        var path = $"{ApiEndpoints.Sessions}/{id:D}";
        Assert.AreEqual(path, created.Headers.Location?.OriginalString);
        using var replayed = await client.PostAsJsonAsync(ApiEndpoints.Sessions, create, CancellationToken);
        Assert.AreEqual(HttpStatusCode.OK, replayed.StatusCode);
        Assert.AreEqual(detail.Session, (await Read<SessionDetailDto>(replayed)).Session);
        using var list = await client.GetAsync($"{ApiEndpoints.Sessions}?status=Active&limit=1", CancellationToken);
        Assert.AreEqual(HttpStatusCode.OK, list.StatusCode);
        Assert.AreEqual(detail.Session, (await Read<SessionListDto>(list)).Items.Single());

        var sessions = app.Services.GetRequiredService<SessionService>();
        var turnId = Guid.NewGuid();
        const string userText = "  Eredeti kérdés.\n";
        Assert.AreEqual(ChatTurnStatus.Pending, sessions.BeginTurn(new ChatTurnStart(id, detail.MainHistoryId,
            turnId, PrivateSessionTestData.Route, userText), CancellationToken).Receipt.Status);
        var modelCall = new ModelCall(Guid.NewGuid(), id, turnId, ModelCallStatus.Recorded,
            ReportedTokens: new ModelTokensDto(Total: 42), EstimatedTokens: new ModelTokensDto(Total: 40));
        Assert.AreEqual(modelCall, sessions.RecordCall(modelCall, CancellationToken));
        var response = new ChatResponseDto("  Eredeti válasz.  ");
        var expected = sessions.FinishTurn(new ChatTurnFinish(id, turnId, ChatTurnStatus.Completed, response), CancellationToken);

        using var storedTurn = await client.GetAsync($"{path}/turns/{turnId:D}", CancellationToken);
        Assert.AreEqual(HttpStatusCode.OK, storedTurn.StatusCode);
        Assert.AreEqual(expected, await Read<ChatTurnDetailDto>(storedTurn));
        using var entries = await client.GetAsync($"{path}/histories/{detail.MainHistoryId:D}/entries", CancellationToken);
        Assert.AreEqual(HttpStatusCode.OK, entries.StatusCode);
        CollectionAssert.AreEqual(new[] { userText, response.Text }, (await Read<HistoryPageDto>(entries)).Items.Select(entry => entry.Content).ToArray());
        using var usageResponse = await client.GetAsync($"{path}/usage?historyId={detail.MainHistoryId:D}", CancellationToken);
        Assert.AreEqual(HttpStatusCode.OK, usageResponse.StatusCode);
        var usage = await Read<SessionUsageDto>(usageResponse);
        Assert.AreEqual(modelCall.ReportedTokens, usage.ReportedTokens);
        Assert.AreEqual(modelCall.EstimatedTokens, usage.EstimatedTokens);
        Assert.AreEqual(500L, usage.Budget?.MaxTokens);

        using var conflict = await client.PatchAsJsonAsync(path, new UpdateSessionRequestDto(detail.Session.Version, "Stale"), CancellationToken);
        Assert.AreEqual(HttpStatusCode.Conflict, conflict.StatusCode);
        Assert.AreEqual(SessionErrorCode.Conflict, (await Read<SessionErrorDto>(conflict)).Code);
        using var invalid = await client.GetAsync($"{ApiEndpoints.Sessions}?limit=101", CancellationToken);
        Assert.AreEqual(HttpStatusCode.BadRequest, invalid.StatusCode);
        Assert.AreEqual(SessionErrorCode.InvalidRequest, (await Read<SessionErrorDto>(invalid)).Code);
        using var fetched = await client.GetAsync(path, CancellationToken);
        Assert.AreEqual(HttpStatusCode.OK, fetched.StatusCode);
        var current = await Read<SessionDetailDto>(fetched);
        using var archived = await client.PatchAsJsonAsync(path,
            new UpdateSessionRequestDto(current.Session.Version, "Archived session", SessionStatus.Archived), CancellationToken);
        Assert.AreEqual(HttpStatusCode.OK, archived.StatusCode);
        var final = await Read<SessionDetailDto>(archived);
        Assert.AreEqual(SessionStatus.Archived, final.Session.Status);
        using var deleted = await client.DeleteAsync($"{path}?expectedVersion={final.Session.Version}", CancellationToken);
        Assert.AreEqual(HttpStatusCode.NoContent, deleted.StatusCode);
        using var absent = await client.GetAsync(path, CancellationToken);
        Assert.AreEqual(HttpStatusCode.NotFound, absent.StatusCode);
        Assert.AreEqual(SessionErrorCode.NotFound, (await Read<SessionErrorDto>(absent)).Code);
    }

    [TestMethod]
    public async Task EachHostUsesOnlyItsOwnScopeKeyAndDatabase()
    {
        using var data = new PrivateSessionTestData();
        var interactiveKey = data.CreateKey(SessionDataScope.Interactive);
        var benchmarkKey = data.CreateKey(SessionDataScope.Benchmark);
        await using var interactive = BuildHost(data.Paths, SessionDataScope.Interactive, enabled: true);
        await using var benchmark = BuildHost(data.Paths, SessionDataScope.Benchmark, enabled: true);
        await interactive.StartAsync(CancellationToken);
        await benchmark.StartAsync(CancellationToken);
        using var client = CreateClient(interactive, interactiveKey);
        using var benchmarkClient = CreateClient(benchmark, interactiveKey);
        using var denied = await benchmarkClient.GetAsync(ApiEndpoints.Sessions, CancellationToken);
        Assert.AreEqual(HttpStatusCode.Unauthorized, denied.StatusCode);
        benchmarkClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", benchmarkKey);

        var request = new CreateSessionRequestDto(Guid.NewGuid(), "Same request ID");
        using var interactiveResponse = await client.PostAsJsonAsync(ApiEndpoints.Sessions, request, CancellationToken);
        using var benchmarkResponse = await benchmarkClient.PostAsJsonAsync(ApiEndpoints.Sessions, request, CancellationToken);
        Assert.AreEqual(HttpStatusCode.Created, interactiveResponse.StatusCode);
        Assert.AreEqual(HttpStatusCode.Created, benchmarkResponse.StatusCode);
        var interactiveId = (await Read<SessionDetailDto>(interactiveResponse)).Session.SessionId;
        var benchmarkId = (await Read<SessionDetailDto>(benchmarkResponse)).Session.SessionId;
        Assert.AreNotEqual(interactiveId, benchmarkId);
        using var benchmarkForeign = await benchmarkClient.GetAsync($"{ApiEndpoints.Sessions}/{interactiveId:D}", CancellationToken);
        using var interactiveForeign = await client.GetAsync($"{ApiEndpoints.Sessions}/{benchmarkId:D}", CancellationToken);
        Assert.AreEqual(HttpStatusCode.NotFound, benchmarkForeign.StatusCode);
        Assert.AreEqual(HttpStatusCode.NotFound, interactiveForeign.StatusCode);
        Assert.IsTrue(File.Exists(data.Paths.GetSessionDatabaseFile(SessionDataScope.Interactive)));
        Assert.IsTrue(File.Exists(data.Paths.GetSessionDatabaseFile(SessionDataScope.Benchmark)));
    }

    [TestMethod]
    public async Task DisabledFeatureStartsWithoutAnySessionFiles()
    {
        using var data = new PrivateSessionTestData();
        await using var app = BuildHost(data.Paths, SessionDataScope.Interactive, enabled: false);
        await app.StartAsync(CancellationToken);
        using var client = CreateClient(app);
        using var health = await client.GetAsync(ApiEndpoints.Health, CancellationToken);
        using var denied = await client.GetAsync(ApiEndpoints.Sessions, CancellationToken);
        Assert.AreEqual(HttpStatusCode.OK, health.StatusCode);
        Assert.AreEqual(HttpStatusCode.Unauthorized, denied.StatusCode);
        Assert.IsFalse(Directory.EnumerateFileSystemEntries(data.Paths.RootPath).Any());
    }

    [TestMethod]
    public async Task EnabledFeatureFailsBeforeOpeningStorageWithoutAValidKey()
    {
        using var data = new PrivateSessionTestData();
        data.WriteKey(SessionDataScope.Interactive, "invalid test key");
        await using var app = BuildHost(data.Paths, SessionDataScope.Interactive, enabled: true);
        await Assert.ThrowsExactlyAsync<InvalidDataException>(() => app.StartAsync(CancellationToken));
        Assert.IsFalse(Directory.Exists(Path.Combine(data.Paths.RootPath, "Sessions")));
    }

    [TestMethod]
    public async Task EnabledFeatureRejectsAKeyReadableByOtherUsers()
    {
        using var data = new PrivateSessionTestData();
        data.WriteKey(SessionDataScope.Interactive, Convert.ToHexString(RandomNumberGenerator.GetBytes(32)));
        var keyFile = new FileInfo(data.Paths.GetSessionClientKeyFile(SessionDataScope.Interactive));
        if (OperatingSystem.IsWindows())
        {
            var permissions = keyFile.GetAccessControl(AccessControlSections.Access);
            permissions.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.WorldSid, null),
                FileSystemRights.Read, AccessControlType.Allow));
            keyFile.SetAccessControl(permissions);
        }
        else
        {
            File.SetUnixFileMode(keyFile.FullName, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead);
        }

        await using var app = BuildHost(data.Paths, SessionDataScope.Interactive, enabled: true);
        await Assert.ThrowsExactlyAsync<InvalidDataException>(() => app.StartAsync(CancellationToken));
        Assert.IsFalse(Directory.Exists(Path.Combine(data.Paths.RootPath, "Sessions")));
    }

    private static WebApplication BuildHost(LocalDataPaths paths, SessionDataScope scope, bool enabled)
    {
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(server => server.Listen(IPAddress.Loopback, 0));
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            [$"{SessionsOptions.SectionName}:Enabled"] = enabled ? "true" : "false",
            [$"{SessionsOptions.SectionName}:Scope"] = scope.ToString(),
            [$"{SessionsOptions.SectionName}:Budget:MaxTokens"] = "500"
        });
        builder.Services.AddSingleton(paths);
        builder.Services.AddSingleton<TimeProvider>(new PrivateSessionTestData.Clock());
        builder.Services.AddSessions(builder.Configuration);
        SessionAccessRegistration.Register(builder.Services);
        builder.Services.AddControllers().AddApplicationPart(typeof(SessionsController).Assembly);
        var app = builder.Build();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapControllers();
        return app;
    }

    private static HttpClient CreateClient(WebApplication app, string? key = null)
    {
        var client = new HttpClient(new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false })
        {
            BaseAddress = new Uri(app.Urls.Single()),
            Timeout = TimeSpan.FromSeconds(10)
        };
        if (key is not null)
        {
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", key);
        }

        return client;
    }

    private async Task<T> Read<T>(HttpResponseMessage response) where T : class
    {
        var payload = await response.Content.ReadFromJsonAsync<T>(CancellationToken);
        Assert.IsNotNull(payload);
        return payload;
    }
}
