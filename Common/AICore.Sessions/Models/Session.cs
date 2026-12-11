namespace AICore.Sessions.Models;

public sealed record Session(SessionSummaryDto Summary, Guid CreateRequestId, string? RequestedTitle, History MainHistory)
{
    public static void RequireActive(SessionSummaryDto session)
    {
        if (session.Status != SessionStatus.Active)
        {
            throw new SessionException(SessionErrorCode.Archived);
        }
    }

    public static void RequireVersion(SessionSummaryDto session, long expectedVersion)
    {
        if (session.Version != expectedVersion)
        {
            throw new SessionException(SessionErrorCode.Conflict);
        }
    }
}

public sealed record CreatedSession(SessionDetailDto Detail, bool Created);

public sealed record SessionListPosition(long UpdatedAtMilliseconds, Guid SessionId)
{
    public string Encode(SessionStatus? status) =>
        string.Create(CultureInfo.InvariantCulture, $"{UpdatedAtMilliseconds}.{SessionId:D}.{(int?)status}");

    public static SessionListPosition? Decode(string? cursor, SessionStatus? status)
    {
        if (cursor is null)
        {
            return null;
        }

        var parts = cursor.Length <= 80 ? cursor.Split('.') : [];
        if (parts.Length != 3 || !long.TryParse(parts[0], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var updated)
            || updated < DateTimeOffset.MinValue.ToUnixTimeMilliseconds() || updated > DateTimeOffset.MaxValue.ToUnixTimeMilliseconds()
            || !Guid.TryParseExact(parts[1], "D", out var sessionId) || sessionId == Guid.Empty
            || parts[2] != (((int?)status)?.ToString(CultureInfo.InvariantCulture) ?? string.Empty))
        {
            throw new SessionException(SessionErrorCode.InvalidRequest);
        }

        return new SessionListPosition(updated, sessionId);
    }
}
