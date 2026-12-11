namespace AICore.Sessions.Models;

public sealed record ChatTurnStart(Guid SessionId, Guid HistoryId, Guid RequestId, ModelRouteDto Route, string Prompt,
    HistoryBranchDto? Branch = null);

public sealed record ChatTurnAdmission(ChatTurnDetailDto Turn, bool Created);

public sealed record ChatTurnFinish(Guid SessionId, Guid RequestId, ChatTurnStatus Status, ChatResponseDto? Response = null);
