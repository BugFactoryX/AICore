namespace AICore.Benchmark.Clients;

internal sealed class BenchmarkApiClient(IHttpClientFactory factory, IOptions<ApiOptions> settings, ILogger<BenchmarkApiClient> logger)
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
            if (matches is [var target] && target.RuntimeRevision is { PromptSha256.Length: 64, Catalog: not null } revision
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

    public async Task<HubConnection> ConnectAsync(int timeoutSeconds, CancellationToken cancellationToken)
    {
        var connection = new HubConnectionBuilder().WithUrl(new Uri(settings.Value.BaseUrl, ApiEndpoints.ChatHub), options =>
        {
            options.Transports = HttpTransportType.WebSockets;
            options.SkipNegotiation = true;
            options.WebSocketFactory = OpenWebSocketAsync;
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

    private async ValueTask<WebSocket> OpenWebSocketAsync(WebSocketConnectionContext context, CancellationToken cancellationToken)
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
        or HubException or JsonException or IOException or InvalidOperationException or OperationCanceledException;
}
