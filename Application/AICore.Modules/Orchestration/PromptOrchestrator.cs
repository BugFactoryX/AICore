namespace AICore.Modules.Orchestration;

public sealed class PromptOrchestrator(IReadOnlyList<IChatModule> modules, SessionService sessions, ILogger<PromptOrchestrator> logger)
{
    public async Task<ChatResponseDto> ExecuteAsync(ChatRequestDto request, Guid correlationId, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var module = request.ModuleId is null && modules.Count == 1
            ? modules[0]
            : modules.FirstOrDefault(candidate => string.Equals(candidate.Id, request.ModuleId, StringComparison.OrdinalIgnoreCase));
        if (module is null)
        {
            logger.LogInformation("Chat module selection rejected the request.");
            return new ChatResponseDto(string.Empty) { ErrorCode = ChatErrorCode.InvalidModule };
        }

        logger.LogInformation("Dispatching chat for module {ModuleId}.", module.Id);
        if (!request.UsesSession)
        {
            return await module.ExecuteAsync(new ChatPrompt(request.Prompt), null, cancellationToken);
        }

        if (request.SessionId is not { } sessionId || request.RequestId is not { } requestId || request.HistoryId == Guid.Empty)
        {
            return Failure(ChatErrorCode.InvalidSessionRequest);
        }

        var runtime = module.RuntimeSettings;
        var route = new ModelRouteDto(module.Id, runtime.ConnectionId, runtime.Provider, runtime.ModelId);
        try
        {
            var admission = sessions.AdmitTurn(new ChatTurnStart(sessionId, request.HistoryId ?? Guid.Empty, requestId, route,
                request.Prompt, request.Branch), cancellationToken);
            if (!admission.Created)
            {
                return Replay(admission.Turn);
            }

            return await ExecuteTurnAsync(module, request.Prompt, new SessionTurnContext(admission.Turn.Receipt, runtime), correlationId,
                cancellationToken);
        }
        catch (SessionException exception)
        {
            return Failure(MapError(exception.Code));
        }
    }

    private async Task<ChatResponseDto> ExecuteTurnAsync(IChatModule module, string prompt, SessionTurnContext context, Guid correlationId,
        CancellationToken cancellationToken)
    {
        ChatResponseDto response;
        ChatTurnStatus status;
        try
        {
            response = await module.ExecuteAsync(new ChatPrompt(prompt), context, cancellationToken);
            status = response.ErrorCode is null ? ChatTurnStatus.Completed : ChatTurnStatus.Rejected;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            try
            {
                var cancelled = CompleteTurn(context.Turn, ChatTurnStatus.Cancelled, Failure(ChatErrorCode.SessionTurnInterrupted), correlationId);
                logger.LogInformation("Session turn {RequestId} ended with {Status}.", context.Turn.RequestId, cancelled.Turn?.Status);
            }
            catch (Exception exception) when (exception is SessionException or OperationCanceledException)
            {
                logger.LogWarning("Session turn {RequestId} requires restart recovery ({FailureType}).",
                    context.Turn.RequestId, exception.GetType().Name);
            }

            throw;
        }
        catch (SessionException exception)
        {
            response = Failure(MapError(exception.Code));
            status = exception.Code == SessionErrorCode.StorageUnavailable ? ChatTurnStatus.Failed : ChatTurnStatus.Rejected;
        }
        catch (LlmClientException exception)
        {
            response = Failure(exception.Code);
            status = ChatTurnStatus.Failed;
        }
        catch (Exception exception) when (exception is OperationCanceledException or TimeoutException
            or HttpRequestException { StatusCode: HttpStatusCode.RequestTimeout or HttpStatusCode.GatewayTimeout })
        {
            response = Failure(ChatErrorCode.ProviderTimeout);
            status = ChatTurnStatus.Failed;
        }
        catch (Exception exception)
        {
            logger.LogError("Session turn {RequestId} failed ({FailureType}).", context.Turn.RequestId, exception.GetType().Name);
            response = Failure(ChatErrorCode.RequestFailed);
            status = ChatTurnStatus.Failed;
        }

        return CompleteTurn(context.Turn, status, response, correlationId);
    }

    private ChatResponseDto CompleteTurn(ChatTurnReceiptDto turn, ChatTurnStatus status, ChatResponseDto response, Guid correlationId)
    {
        // Store the terminal outcome even when the connection has already closed.
        var finish = new ChatTurnFinish(turn.SessionId, turn.RequestId, status, response with { CorrelationId = correlationId });
        using var finalization = new CancellationTokenSource(sessions.StorageTimeout);
        try
        {
            var stored = sessions.FinishTurn(finish, finalization.Token);
            return Replay(stored);
        }
        catch (OperationCanceledException) when (finalization.IsCancellationRequested)
        {
            throw new SessionException(SessionErrorCode.StorageUnavailable);
        }
    }

    private static ChatResponseDto Replay(ChatTurnDetailDto turn) => (turn.Response ?? Failure(turn.Receipt.Status switch
    {
        ChatTurnStatus.Pending => ChatErrorCode.SessionTurnPending,
        ChatTurnStatus.Cancelled or ChatTurnStatus.Interrupted => ChatErrorCode.SessionTurnInterrupted,
        _ => ChatErrorCode.RequestFailed
    })) with
    { Turn = turn.Receipt };

    private static ChatResponseDto Failure(ChatErrorCode code) => new(string.Empty) { ErrorCode = code };

    private static ChatErrorCode MapError(SessionErrorCode code) => code switch
    {
        SessionErrorCode.InvalidRequest => ChatErrorCode.InvalidSessionRequest,
        SessionErrorCode.NotFound => ChatErrorCode.SessionNotFound,
        SessionErrorCode.Conflict or SessionErrorCode.Archived => ChatErrorCode.SessionConflict,
        SessionErrorCode.ContextLimitExceeded => ChatErrorCode.ContextLimitExceeded,
        SessionErrorCode.BudgetExceeded => ChatErrorCode.SessionBudgetExceeded,
        SessionErrorCode.ModelUnavailable => ChatErrorCode.SessionModelUnavailable,
        _ => ChatErrorCode.SessionStorageUnavailable
    };
}
