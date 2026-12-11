namespace AICore.API.Hubs;

public sealed class ChatHub(PromptOrchestrator orchestrator, ILogger<ChatHub> logger) : Hub
{
    internal const string FailureLogTemplate = "Chat {ChatId} failed ({FailureType}, HTTP status {StatusCode}).";

    [HubMethodName(ApiEndpoints.ChatMethod)]
    public async Task<ChatResponseDto> ChatAsync(ChatRequestDto? request)
    {
        var correlationId = Guid.NewGuid();
        using var scope = logger.BeginScope("ChatId={ChatId}", correlationId);
        var started = Stopwatch.GetTimestamp();
        var cancellationToken = Context.ConnectionAborted;
        try
        {
            if (request is null || string.IsNullOrWhiteSpace(request.Prompt))
            {
                logger.LogInformation("Chat input validation rejected the request.");
                return Failure(ChatErrorCode.InvalidPrompt, correlationId);
            }

            if (request.UsesSession && (Context.GetHttpContext() is not { } http
                || !(await http.AuthenticateAsync(SessionAuthenticationHandler.SchemeName)).Succeeded))
            {
                return Failure(ChatErrorCode.AuthenticationRequired, correlationId);
            }

            var response = await orchestrator.ExecuteAsync(request, correlationId, cancellationToken);
            logger.LogInformation("Chat completed with result code {ErrorCode}.", response.ErrorCode);
            return response with { CorrelationId = response.CorrelationId ?? correlationId };
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            logger.LogInformation("Chat was cancelled by the caller.");
            throw;
        }
        catch (LlmClientException exception)
        {
            if (exception.Code is ChatErrorCode.ProviderUnavailable or ChatErrorCode.InvalidProviderResponse or ChatErrorCode.NetworkError)
            {
                logger.LogError(FailureLogTemplate, correlationId, exception.Code, exception.StatusCode);
            }
            else
            {
                logger.LogWarning("Chat provider returned {ErrorCode} (HTTP status {StatusCode}).", exception.Code, exception.StatusCode);
            }

            return Failure(exception.Code, correlationId);
        }
        catch (Exception exception) when (exception is OperationCanceledException or TimeoutException
            or HttpRequestException { StatusCode: HttpStatusCode.RequestTimeout or HttpStatusCode.GatewayTimeout })
        {
            logger.LogWarning("Chat timed out ({FailureType}, HTTP status {StatusCode}).", exception.GetType().Name,
                (exception as HttpRequestException)?.StatusCode);
            return Failure(ChatErrorCode.ProviderTimeout, correlationId);
        }
        catch (Exception exception)
        {
            logger.LogError(FailureLogTemplate, correlationId, exception.GetType().Name,
                (exception as HttpRequestException)?.StatusCode);
            return Failure(ChatErrorCode.RequestFailed, correlationId);
        }
        finally
        {
            logger.LogInformation("Chat processing ended after {DurationMs} ms.", Stopwatch.GetElapsedTime(started).TotalMilliseconds);
        }
    }

    private static ChatResponseDto Failure(ChatErrorCode code, Guid correlationId) =>
        new(string.Empty) { ErrorCode = code, CorrelationId = correlationId };
}
