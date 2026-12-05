using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Web;
using IACore.LLMClients.Clients.OpenAI.Models;

namespace IACore.LLMClients.Clients.OpenAI;

internal sealed class ChatGptLoopback : IDisposable
{
    private const string CallbackPath = "/auth/callback";
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);

    public ChatGptLoopback()
    {
        _listener.Start();
        var port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        RedirectUri = new Uri($"http://127.0.0.1:{port}{CallbackPath}");
    }

    public Uri RedirectUri { get; }

    public async Task<ChatGptCallbackResult> WaitAsync(string state, CancellationToken cancellationToken)
    {
        while (true)
        {
            using var connection = await _listener.AcceptTcpClientAsync(cancellationToken);
            using var requestTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            requestTimeout.CancelAfter(TimeSpan.FromSeconds(5));

            try
            {
                using var stream = connection.GetStream();
                var result = await ProcessCallbackAsync(stream, state, requestTimeout.Token);
                if (result is not null)
                {
                    return result;
                }
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                // A stalled connection does not end the authorization attempt.
            }
            catch (IOException)
            {
                // The browser can close a loopback connection before sending a callback.
            }
        }
    }

    public void Dispose()
    {
        _listener.Stop();
    }

    private async Task<ChatGptCallbackResult?> ProcessCallbackAsync(Stream stream, string state, CancellationToken cancellationToken)
    {
        var result = ParseCallback(await ReadHeadersAsync(stream, cancellationToken), state);
        var status = result is null ? "400 Bad Request" : "200 OK";
        var body = result is null ? "Invalid request." : "Return to IACore to finish signing in.";
        var reply = $"HTTP/1.1 {status}\r\nContent-Type: text/plain; charset=utf-8\r\nCache-Control: no-store\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n{body}";
        try
        {
            await stream.WriteAsync(Encoding.UTF8.GetBytes(reply), cancellationToken);
        }
        catch (Exception exception) when (result is not null && exception is IOException or OperationCanceledException)
        {
            // The browser acknowledgement is best-effort after the callback has been validated.
        }

        return result;
    }

    private ChatGptCallbackResult? ParseCallback(string headers, string state)
    {
        var lines = headers.Split("\r\n", StringSplitOptions.None);
        if (lines[0].Split(' ', 3) is not ["GET", var target, "HTTP/1.1" or "HTTP/1.0"]
            || !target.StartsWith(CallbackPath + "?", StringComparison.Ordinal)
            || Array.FindIndex(lines, line => line.Equals($"Host: {RedirectUri.Authority}", StringComparison.OrdinalIgnoreCase)) < 0)
        {
            return null;
        }

        var query = HttpUtility.ParseQueryString(target[CallbackPath.Length..]);
        if (query.GetValues("state") is not [var callbackState] || !string.Equals(callbackState, state, StringComparison.Ordinal))
        {
            return null;
        }

        return new ChatGptCallbackResult(query["code"], query["client_id"], query["error"]);
    }

    private static async Task<string> ReadHeadersAsync(Stream stream, CancellationToken cancellationToken)
    {
        var buffer = new byte[16 * 1024];
        var length = 0;
        while (length < buffer.Length)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(length), cancellationToken);
            if (read == 0)
            {
                break;
            }

            var searchStart = Math.Max(0, length - 3);
            length += read;
            var headerEnd = buffer.AsSpan(searchStart, length - searchStart).IndexOf("\r\n\r\n"u8);
            if (headerEnd >= 0)
            {
                return Encoding.ASCII.GetString(buffer, 0, searchStart + headerEnd);
            }
        }

        return string.Empty;
    }
}
