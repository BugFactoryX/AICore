namespace IACore.Console.Clients;

internal sealed class ChatHubClient(HubConnection connection, ILogger<ChatHubClient> logger)
{
    public async Task<ChatResponseDto> ChatAsync(ChatRequestDto request, CancellationToken cancellationToken)
    {
        try
        {
            if (connection.State == HubConnectionState.Disconnected)
            {
                await connection.StartAsync(cancellationToken);
            }

            return await connection.InvokeAsync<ChatResponseDto>(ApiEndpoints.ChatMethod, request, cancellationToken)
                ?? throw new JsonException("The API did not return a chat response.");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            try
            {
                // SignalR owns the close timeout and does not observe a token passed to StopAsync.
                await connection.StopAsync();
            }
            catch (Exception exception) when (exception is HttpRequestException or WebSocketException or IOException
                or InvalidOperationException or OperationCanceledException or TimeoutException)
            {
                logger.LogWarning("SignalR shutdown after cancellation failed ({FailureType}).", exception.GetType().Name);
            }

            throw;
        }
    }
}
