namespace AICore.Console.Clients;

internal sealed class LoopbackTransportHandler(InteractiveSessionKey? sessionKey = null) : DelegatingHandler(new HttpClientHandler
{
    AllowAutoRedirect = false,
    UseProxy = false
})
{
    private const string BearerScheme = "Bearer";

    public static async ValueTask<WebSocket> ConnectWebSocketAsync(WebSocketConnectionContext context, string sessionKey,
        CancellationToken cancellationToken)
    {
        RequireLoopback(context.Uri);
        using var invoker = new HttpMessageInvoker(new LoopbackTransportHandler());
        var socket = new ClientWebSocket();
        try
        {
            socket.Options.SetRequestHeader("Authorization", new AuthenticationHeaderValue(BearerScheme, sessionKey).ToString());
            socket.Options.SetRequestHeader(ApiEndpoints.SessionScopeHeader, InteractiveSessionKey.Scope);
            await socket.ConnectAsync(context.Uri, invoker, cancellationToken);
            return socket;
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        RequireLoopback(request.RequestUri);
        if (sessionKey is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue(BearerScheme, sessionKey.Value);
            request.Headers.Add(ApiEndpoints.SessionScopeHeader, InteractiveSessionKey.Scope);
        }

        return base.SendAsync(request, cancellationToken);
    }

    private static void RequireLoopback(Uri? uri)
    {
        if (uri is not { IsAbsoluteUri: true, IsLoopback: true })
        {
            throw new HttpRequestException("The console transport requires a loopback API endpoint.");
        }
    }
}
