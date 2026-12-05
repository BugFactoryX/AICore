namespace IACore.Console.Clients;

internal sealed class ChatHubClient(HubConnection connection)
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
            await connection.StopAsync();
            throw;
        }
    }
}
