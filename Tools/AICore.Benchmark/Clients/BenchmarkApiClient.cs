namespace AICore.Benchmark.Clients;

internal sealed class BenchmarkApiClient(IHttpClientFactory factory, IOptions<ApiOptions> settings, Lazy<LocalDataPaths> paths, ILogger<BenchmarkApiClient> logger)
{
    internal const string HttpClientName = "BenchmarkApi";
    internal const int MaxMetadataBytes = 64 * 1024;

    public async Task<ActiveModuleDto> GetActiveTargetAsync(string moduleId, int timeoutSeconds, CancellationToken cancellationToken)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(timeoutSeconds));
        using var client = factory.CreateClient(HttpClientName);
        try
        {
            using var health = await client.GetAsync(ApiEndpoints.Health, HttpCompletionOption.ResponseHeadersRead, deadline.Token);
            health.EnsureSuccessStatusCode();
            using var metadata = await client.GetAsync(ApiEndpoints.ActiveModules, HttpCompletionOption.ResponseContentRead, deadline.Token);
            metadata.EnsureSuccessStatusCode();
            var modules = await metadata.Content.ReadFromJsonAsync<ActiveModuleDto[]>(deadline.Token);
            var matches = modules?.Where(module => module is not null
                && string.Equals(module.ModuleId, moduleId, StringComparison.OrdinalIgnoreCase)).Take(2).ToArray();
            if (matches is [var target] && target.RuntimeRevision is { PromptSha256.Length: BenchmarkLimits.Sha256HexLength, Catalog: not null } revision
                && target.ModuleId == revision.ModuleId && target.Provider == revision.Provider && target.ModelId == revision.ModelId
                && !string.IsNullOrWhiteSpace(revision.ConnectionId))
            {
                return target;
            }
        }
        catch (Exception exception) when (IsTransportFailure(exception))
        {
            throw TargetUnavailable("metadata", cancellationToken, exception);
        }

        throw TargetUnavailable("metadata", cancellationToken);
    }

    public async Task<HubConnection> ConnectAsync(int timeoutSeconds, CancellationToken cancellationToken, bool useSession = false)
    {
        var connection = new HubConnectionBuilder().WithUrl(new Uri(settings.Value.BaseUrl, ApiEndpoints.ChatHub), options =>
        {
            options.Transports = HttpTransportType.WebSockets;
            options.SkipNegotiation = true;
            options.WebSocketFactory = (context, token) => OpenWebSocketAsync(context, token, useSession);
        }).Build();
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(timeoutSeconds));
        try
        {
            await connection.StartAsync(deadline.Token);
            return connection;
        }
        catch (Exception exception)
        {
            await connection.DisposeAsync();
            if (IsTransportFailure(exception))
            {
                throw TargetUnavailable("WebSocket", cancellationToken, exception);
            }

            throw;
        }
    }

    public async Task<ChatResponseDto> ChatAsync(HubConnection connection, ChatRequestDto request, CancellationToken cancellationToken)
    {
        try
        {
            return await connection.InvokeAsync<ChatResponseDto>(ApiEndpoints.ChatMethod, request, cancellationToken)
                ?? throw TargetUnavailable("chat", cancellationToken);
        }
        catch (Exception exception) when (exception is TimeoutException
            or HttpRequestException { InnerException: TimeoutException }
            or OperationCanceledException { InnerException: TimeoutException })
        {
            cancellationToken.ThrowIfCancellationRequested();
            throw new TimeoutException("The benchmark SignalR invocation timed out.", exception);
        }
        catch (Exception exception) when (IsTransportFailure(exception))
        {
            throw TargetUnavailable("chat", cancellationToken, exception);
        }
    }

    public async Task<SessionDetailDto> CreateSessionAsync(int timeoutSeconds, CancellationToken cancellationToken) =>
        await SessionRequestAsync<SessionDetailDto>(new HttpRequestMessage(HttpMethod.Post, ApiEndpoints.Sessions)
        {
            Content = JsonContent.Create(new CreateSessionRequestDto(Guid.NewGuid(), "Benchmark"))
        }, timeoutSeconds, cancellationToken) ?? throw TargetUnavailable("session", cancellationToken);

    public async Task<SessionDetailDto> ReopenSessionAsync(Guid id, int timeoutSeconds, CancellationToken cancellationToken) =>
        await SessionRequestAsync<SessionDetailDto>(new HttpRequestMessage(HttpMethod.Get, $"{ApiEndpoints.Sessions}/{id:D}"), timeoutSeconds,
            cancellationToken) ?? throw TargetUnavailable("session", cancellationToken);

    public Task<ChatTurnDetailDto?> GetTurnAsync(Guid sessionId, Guid requestId, int timeoutSeconds, CancellationToken cancellationToken) =>
        SessionRequestAsync<ChatTurnDetailDto>(new HttpRequestMessage(HttpMethod.Get,
            $"{ApiEndpoints.Sessions}/{sessionId:D}/turns/{requestId:D}"), timeoutSeconds, cancellationToken, allowMissing: true);

    private async Task<T?> SessionRequestAsync<T>(HttpRequestMessage request, int timeoutSeconds, CancellationToken cancellationToken,
        bool allowMissing = false) where T : class
    {
        using (request)
        using (var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
        using (var client = factory.CreateClient(HttpClientName))
        {
            deadline.CancelAfter(TimeSpan.FromSeconds(timeoutSeconds));
            try
            {
                AddSessionCredentials(client);
                using var response = await client.SendAsync(request, HttpCompletionOption.ResponseContentRead, deadline.Token);
                if (allowMissing && response.StatusCode == HttpStatusCode.NotFound)
                {
                    return null;
                }

                response.EnsureSuccessStatusCode();
                return await response.Content.ReadFromJsonAsync<T>(deadline.Token) ?? throw TargetUnavailable("session", cancellationToken);
            }
            catch (Exception exception) when (IsTransportFailure(exception))
            {
                throw TargetUnavailable("session", cancellationToken, exception);
            }
        }
    }

    private async ValueTask<WebSocket> OpenWebSocketAsync(WebSocketConnectionContext context, CancellationToken cancellationToken, bool useSession)
    {
        if (!context.Uri.IsLoopback)
        {
            throw TargetUnavailable("WebSocket", cancellationToken);
        }

        // Use the same no-redirect and no-proxy handler for the WebSocket upgrade as for REST.
        using var client = factory.CreateClient(HttpClientName);
        var socket = new ClientWebSocket();
        socket.Options.CollectHttpResponseDetails = true;
        try
        {
            if (useSession)
            {
                AddSessionCredentials(client);
            }

            await socket.ConnectAsync(context.Uri, client, cancellationToken);
            return socket;
        }
        catch (Exception exception)
        {
            var statusCode = socket.HttpStatusCode;
            socket.Dispose();
            if (exception is WebSocketException && (int)statusCode >= 300)
            {
                throw new HttpRequestException("The WebSocket upgrade was rejected.", null, statusCode);
            }

            throw;
        }
    }

    private void AddSessionCredentials(HttpClient client)
    {
        if (client.BaseAddress is not { IsLoopback: true })
        {
            throw new BenchmarkRunException(BenchmarkError.TargetUnavailable);
        }

        var key = LocalSessionKey.Read(paths.Value, SessionDataScope.Benchmark);
        try
        {
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Convert.ToHexString(key));
            client.DefaultRequestHeaders.Add(ApiEndpoints.SessionScopeHeader, nameof(SessionDataScope.Benchmark));
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
        }
    }

    private BenchmarkRunException TargetUnavailable(string operation, CancellationToken cancellationToken, Exception? exception = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var reason = exception switch
        {
            null or JsonException => "InvalidResponse",
            OperationCanceledException => "Timeout",
            HttpRequestException { StatusCode: { } status } => $"HTTP {(int)status}",
            HttpRequestException request => request.HttpRequestError.ToString(),
            WebSocketException socket => socket.WebSocketErrorCode.ToString(),
            _ => exception.GetType().Name
        };
        logger.LogWarning("Benchmark API {Operation} failed ({Reason}).", operation, reason);
        return new BenchmarkRunException(BenchmarkError.TargetUnavailable);
    }

    private static bool IsTransportFailure(Exception exception) => exception is HttpRequestException or WebSocketException
        or HubException or JsonException or IOException or InvalidOperationException or OperationCanceledException or UnauthorizedAccessException;
}
