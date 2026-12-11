namespace AICore.Sessions.Exceptions;

public sealed class SessionException(SessionErrorCode code) : InvalidOperationException(code.ToString())
{
    public SessionErrorCode Code { get; } = code;
}
