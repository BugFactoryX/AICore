namespace AICore.Sessions.Services;

public sealed class SessionService(ISessionStore store, TimeProvider timeProvider, SessionsOptions options)
{
    private const int MaxTitleLength = 120;
    private const int MaxIdentifierLength = 160;
    private const int DefaultPageSize = 25;
    private const int MaxPageSize = 100;
    private readonly SessionBudgetDto? _budget = CreateBudget(options.Budget?.MaxTokens, options.Budget?.CostLimitMicros, options.Budget?.Currency);
    private readonly SessionBudgetDto? _branchBudget = CreateBudget(options.Budget?.BranchMaxTokens,
        options.Budget?.BranchCostLimitMicros, options.Budget?.Currency);

    public TimeSpan StorageTimeout => TimeSpan.FromSeconds(options.StorageTimeoutSeconds);

    public CreatedSession Create(CreateSessionRequestDto request, string defaultTitle, CancellationToken cancellationToken)
    {
        RequireId(request.RequestId);
        var requestedTitle = request.Title is null ? null : NormalizeTitle(request.Title);
        var title = requestedTitle ?? NormalizeTitle(defaultTitle);
        var now = timeProvider.GetUtcNow();
        var session = new SessionSummaryDto(Guid.NewGuid(), title, SessionStatus.Active, now, now, Version: 1);
        var main = new HistorySummaryDto(Guid.NewGuid(), null, null, HistoryPurpose.Main, null, now);
        return store.Create(new Session(session, request.RequestId, requestedTitle, new History(session.SessionId, main)), cancellationToken);
    }

    public SessionListDto List(SessionStatus? status, string? cursor, int? limit, CancellationToken cancellationToken)
    {
        if (status.HasValue && !Enum.IsDefined(status.Value))
        {
            throw new SessionException(SessionErrorCode.InvalidRequest);
        }

        return store.List(status, SessionListPosition.Decode(cursor, status), PageSize(limit), cancellationToken);
    }

    public SessionDetailDto Get(Guid sessionId, CancellationToken cancellationToken)
    {
        RequireId(sessionId);
        return store.Get(sessionId, cancellationToken);
    }

    public SessionDetailDto Update(Guid sessionId, UpdateSessionRequestDto request, CancellationToken cancellationToken)
    {
        RequireId(sessionId);
        if (request.ExpectedVersion <= 0 || (request.Title is null && request.Status is null)
            || (request.Status is { } status && !Enum.IsDefined(status)))
        {
            throw new SessionException(SessionErrorCode.InvalidRequest);
        }

        if (request.Title is { } title)
        {
            request = request with { Title = NormalizeTitle(title) };
        }

        return store.Update(sessionId, request, timeProvider.GetUtcNow(), cancellationToken);
    }

    public void Delete(Guid sessionId, long expectedVersion, CancellationToken cancellationToken)
    {
        RequireId(sessionId);
        if (expectedVersion <= 0)
        {
            throw new SessionException(SessionErrorCode.InvalidRequest);
        }

        store.Delete(sessionId, expectedVersion, cancellationToken);
    }

    public HistorySummaryDto AddHistory(CreateHistory request, CancellationToken cancellationToken)
    {
        RequireId(request.SessionId);
        RequireId(request.ParentHistoryId);
        if (request.Purpose == HistoryPurpose.Main || !Enum.IsDefined(request.Purpose) || request.ParentAnchorEntryId == Guid.Empty
            || (request.ScopeKey is { } scope && !IsIdentifier(scope))
            || ((request.Purpose is HistoryPurpose.Module or HistoryPurpose.Task) && request.ScopeKey is null))
        {
            throw new SessionException(SessionErrorCode.InvalidRequest);
        }

        var history = new HistorySummaryDto(Guid.NewGuid(), request.ParentHistoryId, request.ParentAnchorEntryId,
            request.Purpose, request.ScopeKey, timeProvider.GetUtcNow());
        return store.AddHistory(new History(request.SessionId, history), cancellationToken);
    }

    public HistoryPageDto GetEntries(Guid sessionId, Guid historyId, long? cursor, int? limit, CancellationToken cancellationToken)
    {
        RequireId(sessionId);
        RequireId(historyId);
        if (cursor is <= 0)
        {
            throw new SessionException(SessionErrorCode.InvalidRequest);
        }

        return store.GetEntries(sessionId, historyId, cursor, PageSize(limit), cancellationToken);
    }

    public SessionUsageDto GetUsage(Guid sessionId, Guid? historyId, CancellationToken cancellationToken)
    {
        RequireId(sessionId);
        if (historyId == Guid.Empty)
        {
            throw new SessionException(SessionErrorCode.InvalidRequest);
        }

        var usage = store.GetUsage(sessionId, historyId, cancellationToken);
        var limit = historyId is null ? _budget : _branchBudget;
        var empty = usage.ReportedCallCount == 0 && usage.UnreportedCallCount == 0 && usage.ReservedCallCount == 0;
        var usedTokens = empty ? 0L : usage.BudgetedTokens;
        SessionMoneyDto? remainingCost = null;
        if (limit?.CostLimit is { } cap && usage.UnpricedCallCount == 0 && usage.EstimatedCosts.All(cost => cost.Currency == cap.Currency))
        {
            var usedAmount = usage.EstimatedCosts.Sum(cost => cost.AmountMicros);
            remainingCost = new SessionMoneyDto(cap.Currency, Math.Max(0, cap.AmountMicros - usedAmount));
        }

        return usage with
        {
            Budget = _budget,
            BranchBudget = _branchBudget,
            RemainingTokens = limit?.MaxTokens is { } tokens && usedTokens is { } used ? Math.Max(0, tokens - used) : null,
            RemainingCost = remainingCost
        };
    }

    public ChatTurnDetailDto GetTurn(Guid sessionId, Guid requestId, CancellationToken cancellationToken, bool includeBenchmarkUsage = false)
    {
        RequireId(sessionId);
        RequireId(requestId);
        return store.GetTurn(sessionId, requestId, cancellationToken, includeBenchmarkUsage && options.Scope == SessionDataScope.Benchmark);
    }

    public ChatTurnDetailDto BeginTurn(ChatTurnStart request, CancellationToken cancellationToken)
    {
        RequireId(request.HistoryId);
        return AdmitTurn(request, cancellationToken).Turn;
    }

    public ClothingSearchPageDto? GetLatestClothingSearch(ChatTurnReceiptDto turn, CancellationToken cancellationToken) =>
        store.GetLatestClothingSearch(turn, cancellationToken);

    public ChatTurnAdmission AdmitTurn(ChatTurnStart request, CancellationToken cancellationToken)
    {
        RequireId(request.SessionId);
        RequireId(request.RequestId);
        if (string.IsNullOrWhiteSpace(request.Prompt) || !IsIdentifier(request.Route.ModuleId)
            || !IsIdentifier(request.Route.ConnectionId) || !IsIdentifier(request.Route.Provider) || !IsIdentifier(request.Route.ModelId)
            || (request.Branch is { } branch && (branch.Purpose is not (HistoryPurpose.Task or HistoryPurpose.ContextSegment)
                || (branch.ScopeKey is { } scope && !IsIdentifier(scope)) || (branch.Purpose == HistoryPurpose.Task && branch.ScopeKey is null))))
        {
            throw new SessionException(SessionErrorCode.InvalidRequest);
        }

        return store.AdmitTurn(request, timeProvider.GetUtcNow(), cancellationToken);
    }

    public HistoryPageDto GetContextPage(ChatTurnReceiptDto turn, long? before, CancellationToken cancellationToken) =>
        store.GetContextPage(turn, before, MaxPageSize, cancellationToken);

    public SessionModelPolicy GetModelPolicy(ModelRouteDto route, bool useChatGpt)
    {
        var model = options.Models.Find(candidate =>
            string.Equals(candidate.ConnectionId, route.ConnectionId, StringComparison.OrdinalIgnoreCase)
            && string.Equals(candidate.Provider, route.Provider, StringComparison.OrdinalIgnoreCase)
            && string.Equals(candidate.ModelId, route.ModelId, StringComparison.Ordinal));
        var hasBudget = _budget is not null || _branchBudget is not null;
        var hasCostBudget = _budget?.CostLimit is not null || _branchBudget?.CostLimit is not null;
        if (model is null || (useChatGpt && hasBudget) || (hasCostBudget && model.Tariff is null))
        {
            throw new SessionException(SessionErrorCode.ModelUnavailable);
        }

        return new SessionModelPolicy(Math.Min(options.ContextLimitTokens, model.ContextWindowTokens), model.MaxOutputTokens,
            !useChatGpt && model.Tariff is { } tariff ? new SessionTariff(tariff) : null);
    }

    public ChatTurnDetailDto FinishTurn(ChatTurnFinish request, CancellationToken cancellationToken)
    {
        RequireId(request.SessionId);
        RequireId(request.RequestId);
        if (!Enum.IsDefined(request.Status) || request.Status is ChatTurnStatus.Pending or ChatTurnStatus.Interrupted
            || (request.Status == ChatTurnStatus.Completed
                && (request.Response is not { ErrorCode: null } || string.IsNullOrWhiteSpace(request.Response.Text)))
            || (request.Status != ChatTurnStatus.Completed && request.Response is { } response && response.Text.Length != 0))
        {
            throw new SessionException(SessionErrorCode.InvalidRequest);
        }

        return store.FinishTurn(request, timeProvider.GetUtcNow(), cancellationToken);
    }

    public ModelCall RecordCall(ModelCall call, CancellationToken cancellationToken)
    {
        RequireId(call.CallId);
        RequireId(call.SessionId);
        RequireId(call.RequestId);
        if (call.Status is not (ModelCallStatus.Recorded or ModelCallStatus.Uncertain)
            || !ValidTokens(call.ReportedTokens) || !ValidTokens(call.EstimatedTokens)
            || (call.PricingRevision is { } revision && !IsIdentifier(revision))
            || (call.EstimatedCost is { } cost && (!IsCurrency(cost.Currency) || cost.AmountMicros < 0 || call.PricingRevision is null)))
        {
            throw new SessionException(SessionErrorCode.InvalidRequest);
        }

        return store.RecordCall(call, cancellationToken);
    }

    public ReservedModelCall ReserveCall(ChatTurnReceiptDto turn, ModelTokensDto estimate, ModelTokensDto freshEstimate,
        SessionTariff? tariff, CancellationToken cancellationToken)
    {
        if (!ValidEstimate(estimate) || !ValidEstimate(freshEstimate) || freshEstimate.Total > estimate.Total)
        {
            throw new SessionException(SessionErrorCode.InvalidRequest);
        }

        var call = new ModelCall(Guid.NewGuid(), turn.SessionId, turn.RequestId, ModelCallStatus.Reserved,
            EstimatedTokens: estimate, EstimatedCost: tariff?.Estimate(estimate), PricingRevision: tariff?.Revision);
        var fresh = call with { EstimatedTokens = freshEstimate, EstimatedCost = tariff?.Estimate(freshEstimate) };
        return store.ReserveCall(new ModelCallReservation(call, fresh, _budget, _branchBudget), timeProvider.GetUtcNow(), cancellationToken);
    }

    public void SettleCall(ModelCall reserved, ModelCallStatus status, ModelTokensDto? usage, string? modelId,
        long durationMilliseconds, SessionTariff? tariff, CancellationToken cancellationToken)
    {
        if (status is not (ModelCallStatus.Recorded or ModelCallStatus.Uncertain or ModelCallStatus.NotDispatched)
            || durationMilliseconds < 0)
        {
            throw new SessionException(SessionErrorCode.InvalidRequest);
        }

        var reported = ValidTokens(usage) ? usage : null;
        var cost = reported is { Input: not null, Output: not null } && tariff is not null
            ? tariff.Estimate(reported) : reserved.EstimatedCost;
        var call = reserved with
        {
            Status = status,
            ReportedTokens = reported,
            EstimatedCost = cost,
            DurationMilliseconds = durationMilliseconds,
            ReportedModelId = modelId is not null && IsIdentifier(modelId) ? modelId : null
        };
        store.SettleCall(call, cancellationToken);
    }

    public static bool IsCurrency(string currency) =>
        currency.Length == 3 && currency.All(character => character is >= 'A' and <= 'Z');

    private static SessionBudgetDto? CreateBudget(long? tokens, long? micros, string? currency) =>
        tokens.HasValue || micros.HasValue
            ? new SessionBudgetDto(tokens, currency is not null && micros is { } limit ? new SessionMoneyDto(currency, limit) : null)
            : null;

    private static void RequireId(Guid id)
    {
        if (id == Guid.Empty)
        {
            throw new SessionException(SessionErrorCode.InvalidRequest);
        }
    }

    private static string NormalizeTitle(string title)
    {
        var trimmed = title.Trim();
        if (trimmed.Length is 0 or > MaxTitleLength || trimmed.Any(char.IsControl))
        {
            throw new SessionException(SessionErrorCode.InvalidRequest);
        }

        return trimmed;
    }

    private static int PageSize(int? limit) => limit switch
    {
        null => DefaultPageSize,
        >= 1 and <= MaxPageSize => limit.Value,
        _ => throw new SessionException(SessionErrorCode.InvalidRequest)
    };

    private static bool IsIdentifier(string text) =>
        text.Length is > 0 and <= MaxIdentifierLength && !string.IsNullOrWhiteSpace(text) && !text.Any(char.IsControl);

    private static bool ValidEstimate(ModelTokensDto tokens) =>
        tokens is { Input: >= 0, Output: > 0, Total: > 0 } && tokens.Total - tokens.Output == tokens.Input;

    private static bool ValidTokens(ModelTokensDto? tokens)
    {
        if (tokens is null)
        {
            return true;
        }

        return tokens != new ModelTokensDto()
            && tokens is not ({ Input: < 0 } or { Output: < 0 } or { Total: < 0 } or { CachedInput: < 0 }
                or { ReasoningOutput: < 0 } or { CacheWriteInput: < 0 })
            && !(tokens.CachedInput > tokens.Input || tokens.ReasoningOutput > tokens.Output
                || tokens.CacheWriteInput > tokens.Input - (tokens.CachedInput ?? 0));
    }
}
