namespace AICore.Tests.Sessions;

[TestClass]
public sealed class StatefulSignalRTests(TestContext context)
{
    [TestMethod]
    public async Task StatefulInvocationUsesTheRestKeyAndLegacyInvocationRemainsAnonymous()
    {
        var cancellationToken = context.CancellationToken;
        using var data = new PrivateSessionTestData();
        var interactiveKey = data.CreateKey(SessionDataScope.Interactive);
        var benchmarkKey = data.CreateKey(SessionDataScope.Benchmark);
        var provider = new SyntheticChat.Provider();
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(server => server.Listen(IPAddress.Loopback, 0));
        builder.Services.AddSingleton(data.Paths);
        builder.Services.AddSessions(builder.Configuration);
        builder.Services.Configure<SessionsOptions>(options =>
        {
            options.Enabled = true;
            options.Models = [SyntheticChat.Model()];
        });
        SessionAccessRegistration.Register(builder.Services);
        builder.Services.AddSingleton<LlmCallExecutor>();
        builder.Services.AddSingleton<IReadOnlyList<IChatModule>>(services =>
            [new SyntheticChat.Module(services.GetRequiredService<LlmCallExecutor>(), provider)]);
        builder.Services.AddSingleton<PromptOrchestrator>();
        builder.Services.AddSignalR();
        builder.Services.AddControllers().AddApplicationPart(typeof(SessionsController).Assembly);
        await using var app = builder.Build();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapHub<ChatHub>(ApiEndpoints.ChatHub);
        app.MapControllers();
        await app.StartAsync(cancellationToken);

        var baseAddress = new Uri(app.Urls.Single());
        using var client = new HttpClient(new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false })
        {
            BaseAddress = baseAddress
        };
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", interactiveKey);
        using var created = await client.PostAsJsonAsync(ApiEndpoints.Sessions, new CreateSessionRequestDto(Guid.NewGuid(), "SignalR"), cancellationToken);
        Assert.AreEqual(HttpStatusCode.Created, created.StatusCode);
        var session = await created.Content.ReadFromJsonAsync<SessionDetailDto>(cancellationToken);
        Assert.IsNotNull(session);
        var stateful = new ChatRequestDto("stateful") { SessionId = session.Session.SessionId, RequestId = Guid.NewGuid() };

        await using var anonymous = CreateConnection(baseAddress, null);
        await anonymous.StartAsync(cancellationToken);
        var legacy = await anonymous.InvokeAsync<ChatResponseDto>(ApiEndpoints.ChatMethod, new ChatRequestDto("legacy"), cancellationToken);
        Assert.AreEqual("Reply legacy", legacy.Text);
        Assert.IsNull(legacy.Turn);
        var missing = await anonymous.InvokeAsync<ChatResponseDto>(ApiEndpoints.ChatMethod, stateful, cancellationToken);
        Assert.AreEqual(ChatErrorCode.AuthenticationRequired, missing.ErrorCode);
        Assert.IsNull(missing.Turn);

        await using var wrongScope = CreateConnection(baseAddress, benchmarkKey);
        await wrongScope.StartAsync(cancellationToken);
        var denied = await wrongScope.InvokeAsync<ChatResponseDto>(ApiEndpoints.ChatMethod, stateful, cancellationToken);
        Assert.AreEqual(ChatErrorCode.AuthenticationRequired, denied.ErrorCode);
        Assert.HasCount(1, provider.Requests);

        await using var authorized = CreateConnection(baseAddress, interactiveKey);
        await authorized.StartAsync(cancellationToken);
        var result = await authorized.InvokeAsync<ChatResponseDto>(ApiEndpoints.ChatMethod, stateful, cancellationToken);
        Assert.IsNull(result.ErrorCode);
        Assert.AreEqual(session.MainHistoryId, result.Turn?.HistoryId);
        Assert.AreEqual(stateful.RequestId, result.Turn?.RequestId);
        Assert.IsNotNull(result.CorrelationId);
        var replay = await authorized.InvokeAsync<ChatResponseDto>(ApiEndpoints.ChatMethod, stateful, cancellationToken);
        Assert.AreEqual(result, replay);
        Assert.HasCount(2, provider.Requests);
    }

    private static HubConnection CreateConnection(Uri address, string? key) =>
        new HubConnectionBuilder().WithUrl(new Uri(address, ApiEndpoints.ChatHub), options =>
        {
            if (key is not null)
            {
                options.AccessTokenProvider = () => Task.FromResult<string?>(key);
            }
        }).Build();
}
