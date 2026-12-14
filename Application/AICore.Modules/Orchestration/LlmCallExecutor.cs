namespace AICore.Modules.Orchestration;

public sealed class LlmCallExecutor(SessionService sessions, ILogger<LlmCallExecutor> logger)
{
    private const int MessageTokenOverhead = 16;
    private const int RequestTokenOverhead = 32;
    private const int MinOpenAiOutputTokens = 16;
    private const string OpenAiProvider = "OpenAI";

    public async Task<LlmExecutionResult> ExecuteAsync(ILLMClient client, LlmRequestDto request, SessionTurnContext? context,
        CancellationToken cancellationToken, bool includeHistory = true)
    {
        var prepared = context is null ? null : Prepare(request, context, cancellationToken, includeHistory);
        var effective = prepared?.Request ?? request;
        var started = Stopwatch.GetTimestamp();
        var attempted = false;
        LlmResponseDto response;
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            attempted = true;
            response = await client.ChatAsync(effective, cancellationToken);
        }
        catch (Exception exception) when (prepared is not null)
        {
            var failure = exception as LlmClientException;
            var status = !attempted ? ModelCallStatus.NotDispatched
                : failure?.Usage is null ? ModelCallStatus.Uncertain : ModelCallStatus.Recorded;
            try
            {
                Settle(prepared, status, failure?.Usage, failure?.ModelId, started);
            }
            catch (Exception finalization) when (finalization is SessionException or OperationCanceledException)
            {
                logger.LogWarning("The model call {CallId} remains reserved after interrupted finalization ({FailureType}).",
                    prepared.Call.CallId, finalization.GetType().Name);
            }

            throw;
        }

        if (prepared is not null)
        {
            Settle(prepared, ModelCallStatus.Recorded, response.Usage, response.ModelId, started);
        }

        return new LlmExecutionResult(response, effective.History, effective.MaxOutputTokens, effective.ContextWindowTokens);
    }

    private PreparedModelCall Prepare(LlmRequestDto request, SessionTurnContext context, CancellationToken cancellationToken,
        bool includeHistory)
    {
        var turn = context.Turn;
        var policy = sessions.GetModelPolicy(turn.Route, context.RuntimeSettings.UseChatGPT);
        var output = Math.Min(context.RuntimeSettings.MaxTokens ?? policy.MaxOutputTokens, policy.MaxOutputTokens);
        var inputLimit = Math.Min(policy.ContextWindowTokens - output, policy.Tariff?.MaxInputTokens ?? int.MaxValue);
        var baseInput = EstimateTokens(request.SystemPrompt) + EstimateTokens(request.UserPrompt) + RequestTokenOverhead;
        var minOutput = string.Equals(turn.Route.Provider, OpenAiProvider, StringComparison.OrdinalIgnoreCase) ? MinOpenAiOutputTokens : 1;
        if (output < minOutput || baseInput > inputLimit)
        {
            throw new SessionException(SessionErrorCode.ContextLimitExceeded);
        }

        var (history, contextTokens) = includeHistory ? ReadHistory(turn, inputLimit - baseInput, cancellationToken) : (Array.Empty<LlmMessageDto>(), 0L);
        var freshEstimate = new ModelTokensDto(baseInput, output, baseInput + output);
        var estimate = new ModelTokensDto(baseInput + contextTokens, output, baseInput + contextTokens + output);
        var reservation = sessions.ReserveCall(turn, estimate, freshEstimate, policy.Tariff, cancellationToken);
        var effective = request with
        {
            History = reservation.HistoryId == turn.HistoryId ? history : [],
            ContextWindowTokens = policy.ContextWindowTokens,
            MaxOutputTokens = context.RuntimeSettings.UseChatGPT ? null : output
        };
        return new PreparedModelCall(effective, reservation.Call, policy.Tariff);
    }

    private (LlmMessageDto[] History, long Tokens) ReadHistory(ChatTurnReceiptDto turn, long available, CancellationToken cancellationToken)
    {
        var messages = new List<LlmMessageDto>();
        var remaining = available;
        long? before = null;
        do
        {
            var page = sessions.GetContextPage(turn, before, cancellationToken);
            if (page.Items.Length % 2 != 0)
            {
                throw new SessionException(SessionErrorCode.StorageUnavailable);
            }

            for (var index = page.Items.Length - 1; index > 0; index -= 2)
            {
                var assistant = page.Items[index];
                var user = page.Items[index - 1];
                if (assistant.Role != HistoryEntryRole.Assistant || user.Role != HistoryEntryRole.User || assistant.RequestId != user.RequestId)
                {
                    throw new SessionException(SessionErrorCode.StorageUnavailable);
                }

                var pairTokens = EstimateTokens(assistant.Content) + EstimateTokens(user.Content);
                if (pairTokens > remaining)
                {
                    messages.Reverse();
                    return (messages.ToArray(), available - remaining);
                }

                messages.Add(new LlmMessageDto(assistant.Role, assistant.Content));
                messages.Add(new LlmMessageDto(user.Role, user.Content));
                remaining -= pairTokens;
            }

            before = page.NextCursor;
        }
        while (before.HasValue && remaining > 0);

        messages.Reverse();
        return (messages.ToArray(), available - remaining);
    }

    private void Settle(PreparedModelCall prepared, ModelCallStatus status, ModelTokensDto? usage, string? modelId, long started)
    {
        // A possibly dispatched call keeps its ledger entry even after the caller disconnects.
        var durationMilliseconds = (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        using var finalization = new CancellationTokenSource(sessions.StorageTimeout);
        try
        {
            sessions.SettleCall(prepared.Call, status, usage, modelId, durationMilliseconds, prepared.Tariff, finalization.Token);
        }
        catch (OperationCanceledException) when (finalization.IsCancellationRequested)
        {
            throw new SessionException(SessionErrorCode.StorageUnavailable);
        }
    }

    private static long EstimateTokens(string text) => (long)Encoding.UTF8.GetByteCount(text) + MessageTokenOverhead;

    private sealed record PreparedModelCall(LlmRequestDto Request, ModelCall Call, SessionTariff? Tariff);
}

public sealed record LlmExecutionResult(LlmResponseDto Response, LlmMessageDto[] History, int? MaxOutputTokens, int? ContextWindowTokens);
