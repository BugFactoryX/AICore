using System.Net.Http;
using System.Threading.Tasks;
using IACore.BusinessLogic.Features.Chat;
using Microsoft.AspNetCore.SignalR;

namespace IACore.API.Hubs;

public sealed class ChatHub(ChatFeature chatFeature) : Hub
{
    [HubMethodName(ApiEndpoints.ChatMethod)]
    public async Task<ChatResponseDto> ChatAsync(ChatRequestDto? request)
    {
        if (request is null)
        {
            return new ChatResponseDto(string.Empty) { ErrorCode = ChatErrorCode.InvalidPrompt };
        }

        var cancellationToken = Context.ConnectionAborted;
        try
        {
            return await chatFeature.ExecuteAsync(request, cancellationToken);
        }
        catch (ArgumentException)
        {
            return new ChatResponseDto(string.Empty) { ErrorCode = ChatErrorCode.InvalidPrompt };
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new ChatResponseDto(string.Empty) { ErrorCode = ChatErrorCode.ProviderTimeout };
        }
        catch (Exception exception) when (exception is HttpRequestException or JsonException or IOException
            or UnauthorizedAccessException or InvalidOperationException)
        {
            return new ChatResponseDto(string.Empty) { ErrorCode = ChatErrorCode.RequestFailed };
        }
    }
}
