namespace AICore.Console.Clients;

internal sealed class ChatHubClient(HubConnection connection, ILogger<ChatHubClient> logger)
{
    // Include SignalR startup and catalog lookups beyond the packaged provider's five-minute deadline.
    private static readonly TimeSpan TurnTimeout = TimeSpan.FromMinutes(6);

    public HubConnectionState State => connection.State;

    public async Task<ChatResponseDto> ChatAsync(ChatRequestDto request, CancellationToken cancellationToken)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TurnTimeout);
        try
        {
            if (connection.State == HubConnectionState.Disconnected)
            {
                await connection.StartAsync(deadline.Token);
            }

            return await connection.InvokeAsync<ChatResponseDto>(ApiEndpoints.ChatMethod, request, deadline.Token)
                ?? throw new JsonException("The API did not return a chat response.");
        }
        catch (OperationCanceledException exception) when (deadline.IsCancellationRequested)
        {
            try
            {
                // SignalR owns the close timeout and does not observe a token passed to StopAsync.
                await connection.StopAsync();
            }
            catch (Exception closeFailure) when (closeFailure is HttpRequestException or WebSocketException or IOException
                or InvalidOperationException or OperationCanceledException or TimeoutException)
            {
                logger.LogWarning("SignalR shutdown after cancellation failed ({FailureType}).", closeFailure.GetType().Name);
            }

            cancellationToken.ThrowIfCancellationRequested();
            throw new TimeoutException("The chat invocation timed out.", exception);
        }
        catch (Exception exception) when (IsTimeout(exception))
        {
            cancellationToken.ThrowIfCancellationRequested();
            throw new TimeoutException("The SignalR operation timed out.", exception);
        }
    }

    private static bool IsTimeout(Exception exception) => exception is TimeoutException
        or HttpRequestException { InnerException: TimeoutException }
        or OperationCanceledException { InnerException: TimeoutException };
}
