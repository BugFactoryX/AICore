namespace AICore.Sessions.Abstractions;

public interface ISessionStore
{
    void Initialize(DateTimeOffset now, CancellationToken cancellationToken);
    string CreateBackup(DateTimeOffset now, CancellationToken cancellationToken);
    CreatedSession Create(Session session, CancellationToken cancellationToken);
    SessionListDto List(SessionStatus? status, SessionListPosition? before, int limit, CancellationToken cancellationToken);
    SessionDetailDto Get(Guid sessionId, CancellationToken cancellationToken);
    SessionDetailDto Update(Guid sessionId, UpdateSessionRequestDto request, DateTimeOffset updatedAt, CancellationToken cancellationToken);
    void Delete(Guid sessionId, long expectedVersion, CancellationToken cancellationToken);
    HistorySummaryDto AddHistory(History history, CancellationToken cancellationToken);
    HistoryPageDto GetEntries(Guid sessionId, Guid historyId, long? before, int limit, CancellationToken cancellationToken);
    HistoryPageDto GetContextPage(ChatTurnReceiptDto turn, long? before, int limit, CancellationToken cancellationToken);
    SessionUsageDto GetUsage(Guid sessionId, Guid? historyId, CancellationToken cancellationToken);
    ChatTurnDetailDto GetTurn(Guid sessionId, Guid requestId, CancellationToken cancellationToken, bool includeUsage = false);
    ClothingSearchPageDto? GetLatestClothingSearch(ChatTurnReceiptDto turn, CancellationToken cancellationToken);
    ChatTurnAdmission AdmitTurn(ChatTurnStart request, DateTimeOffset startedAt, CancellationToken cancellationToken);
    ChatTurnDetailDto FinishTurn(ChatTurnFinish request, DateTimeOffset finishedAt, CancellationToken cancellationToken);
    ModelCall RecordCall(ModelCall call, CancellationToken cancellationToken);
    ReservedModelCall ReserveCall(ModelCallReservation reservation, DateTimeOffset now, CancellationToken cancellationToken);
    void SettleCall(ModelCall call, CancellationToken cancellationToken);
}
