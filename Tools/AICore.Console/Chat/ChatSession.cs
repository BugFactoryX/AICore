namespace AICore.Console.Chat;

internal sealed class ChatSession(SessionApiClient api)
{
    private SessionDetailDto? detail;
    private HistorySummaryDto? history;

    public SessionDetailDto Detail => detail ?? throw new InvalidOperationException("No conversation is open.");
    public HistorySummaryDto History => history ?? throw new InvalidOperationException("No history is open.");
    public HistoryEntryDto[] Entries { get; private set; } = [];
    public long? OlderCursor { get; private set; }
    public SessionUsageDto? SessionUsage { get; private set; }
    public SessionUsageDto? HistoryUsage { get; private set; }
    public ChatTurnDetailDto? LatestTurn { get; private set; }
    public Guid? PendingRequestId { get; private set; }

    public async Task CreateAsync(CancellationToken cancellationToken)
    {
        var created = await api.CreateAsync(cancellationToken);
        await OpenAsync(created, cancellationToken);
    }

    public async Task OpenAsync(SessionDetailDto session, CancellationToken cancellationToken)
    {
        var sameSession = detail?.Session.SessionId == session.Session.SessionId;
        var selected = sameSession && history is not null ? history.HistoryId
            : MostRecentHistory(session)?.HistoryId ?? session.MainHistoryId;
        await LoadAsync(session, selected, cancellationToken);
        if (!sameSession)
        {
            PendingRequestId = null;
        }

        RestorePendingRequest();
    }

    public static HistorySummaryDto? MostRecentHistory(SessionDetailDto session) => session.Histories
        .Where(candidate => candidate.LastRoute is not null)
        .MaxBy(candidate => candidate.UpdatedAtUtc);

    public async Task SelectHistoryAsync(Guid historyId, CancellationToken cancellationToken)
    {
        var current = await api.GetAsync(Detail.Session.SessionId, cancellationToken);
        await LoadAsync(current, historyId, cancellationToken);
        RestorePendingRequest();
    }

    public async Task LoadOlderAsync(CancellationToken cancellationToken)
    {
        if (OlderCursor is not { } cursor)
        {
            return;
        }

        var older = await api.GetEntriesAsync(Detail.Session.SessionId, History.HistoryId, cursor, cancellationToken);
        Entries = [.. older.Items, .. Entries];
        OlderCursor = older.NextCursor;
    }

    public ChatRequestDto PrepareRequest(string prompt, string moduleId)
    {
        if (PendingRequestId.HasValue || Detail.Session.Status != SessionStatus.Active)
        {
            throw new InvalidOperationException("A new request requires an active session with no pending request.");
        }

        var requestId = Guid.NewGuid();
        PendingRequestId = requestId;
        return new ChatRequestDto(prompt)
        {
            SessionId = Detail.Session.SessionId,
            HistoryId = History.HistoryId,
            RequestId = requestId,
            ModuleId = moduleId
        };
    }

    public async Task<ChatRecovery> RecoverAsync(CancellationToken cancellationToken)
    {
        if (PendingRequestId is not { } requestId)
        {
            return ChatRecovery.None;
        }

        var sessionId = Detail.Session.SessionId;
        var turn = await api.FindTurnAsync(sessionId, requestId, cancellationToken);
        if (turn is null)
        {
            PendingRequestId = null;
            return ChatRecovery.NotFound;
        }

        if (turn.Receipt.Status == StoredTurnStatus.Pending)
        {
            return ChatRecovery.Pending;
        }

        var current = await api.GetAsync(sessionId, cancellationToken);
        await LoadAsync(current, turn.Receipt.HistoryId, cancellationToken, turn);
        PendingRequestId = null;
        return ChatRecovery.Restored;
    }

    public async Task RefreshUsageAsync(CancellationToken cancellationToken)
    {
        var sessionId = Detail.Session.SessionId;
        var session = api.GetUsageAsync(sessionId, null, cancellationToken);
        var scoped = api.GetUsageAsync(sessionId, History.HistoryId, cancellationToken);
        await Task.WhenAll(session, scoped);
        SessionUsage = await session;
        HistoryUsage = await scoped;
    }

    private void RestorePendingRequest()
    {
        if (LatestTurn?.Receipt is { Status: StoredTurnStatus.Pending } receipt)
        {
            PendingRequestId ??= receipt.RequestId;
        }
    }

    private async Task LoadAsync(SessionDetailDto session, Guid historyId, CancellationToken cancellationToken, ChatTurnDetailDto? turn = null)
    {
        var selected = session.Histories.FirstOrDefault(candidate => candidate.HistoryId == historyId)
            ?? throw new JsonException("The selected history was missing from the session.");
        var sessionId = session.Session.SessionId;
        var page = await api.GetEntriesAsync(sessionId, selected.HistoryId, null, cancellationToken);
        var sessionUsage = api.GetUsageAsync(sessionId, null, cancellationToken);
        var historyUsage = api.GetUsageAsync(sessionId, selected.HistoryId, cancellationToken);
        await Task.WhenAll(sessionUsage, historyUsage);
        var latest = turn ?? (page.Items is [.., var last] ? await api.FindTurnAsync(sessionId, last.RequestId, cancellationToken) : null);

        detail = session;
        history = selected;
        Entries = page.Items;
        OlderCursor = page.NextCursor;
        LatestTurn = latest;
        SessionUsage = await sessionUsage;
        HistoryUsage = await historyUsage;
    }
}

internal enum ChatRecovery
{
    None,
    Pending,
    Restored,
    NotFound
}
