namespace AICore.Console.Clients;

internal sealed class LoopbackTransportHandler() : DelegatingHandler(new HttpClientHandler
{
    AllowAutoRedirect = false,
    UseProxy = false
})
{
    public static async ValueTask<WebSocket> ConnectWebSocketAsync(WebSocketConnectionContext context,
        CancellationToken cancellationToken)
    {
        RequireLoopback(context.Uri);
        using var invoker = new HttpMessageInvoker(new LoopbackTransportHandler());
        var socket = new ClientWebSocket();
        try
        {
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
