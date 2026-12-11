namespace AICore.Contracts.Models;

public enum ChatErrorCode
{
    InvalidPrompt = 1,
    ProviderTimeout = 2,
    RequestFailed = 3,
    InvalidModule = 4,
    InvalidApiKey = 5,
    AuthenticationRequired = 6,
    PermissionDenied = 7,
    ModelNotFound = 8,
    InsufficientQuota = 9,
    RateLimit = 10,
    ProviderUnavailable = 11,
    InvalidProviderResponse = 12,
    NetworkError = 13,
    Refusal = 14,
    InvalidSessionRequest = 15,
    SessionNotFound = 16,
    SessionConflict = 17,
    SessionTurnPending = 18,
    SessionTurnInterrupted = 19,
    ContextLimitExceeded = 20,
    SessionBudgetExceeded = 21,
    SessionModelUnavailable = 22,
    SessionStorageUnavailable = 23
}
