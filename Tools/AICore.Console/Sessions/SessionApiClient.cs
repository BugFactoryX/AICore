namespace AICore.Console.Sessions;

internal sealed class SessionApiClient(HttpClient httpClient)
{
    public async Task<SessionDetailDto> CreateAsync(CancellationToken cancellationToken)
    {
        using var response = await httpClient.PostAsJsonAsync(ApiEndpoints.Sessions, new CreateSessionRequestDto(Guid.NewGuid()), cancellationToken);
        return await ReadAsync<SessionDetailDto>(response, cancellationToken);
    }

    public Task<SessionListDto> ListAsync(string? cursor, CancellationToken cancellationToken) =>
        GetAsync<SessionListDto>(cursor is null ? ApiEndpoints.Sessions : $"{ApiEndpoints.Sessions}?cursor={Uri.EscapeDataString(cursor)}",
            cancellationToken);

    public Task<SessionDetailDto> GetAsync(Guid sessionId, CancellationToken cancellationToken) =>
        GetAsync<SessionDetailDto>(SessionPath(sessionId), cancellationToken);

    public async Task<SessionDetailDto> UpdateAsync(SessionSummaryDto session, string? title, SessionStatus? status, CancellationToken cancellationToken)
    {
        using var response = await httpClient.PatchAsJsonAsync(SessionPath(session.SessionId),
            new UpdateSessionRequestDto(session.Version, title, status), cancellationToken);
        return await ReadAsync<SessionDetailDto>(response, cancellationToken);
    }

    public async Task DeleteAsync(SessionSummaryDto session, CancellationToken cancellationToken)
    {
        var path = string.Create(CultureInfo.InvariantCulture, $"{SessionPath(session.SessionId)}?expectedVersion={session.Version}");
        using var response = await httpClient.DeleteAsync(path, cancellationToken);
        response.EnsureSuccessStatusCode();
    }

    public Task<HistoryPageDto> GetEntriesAsync(Guid sessionId, Guid historyId, long? cursor, CancellationToken cancellationToken)
    {
        var path = $"{SessionPath(sessionId)}/histories/{historyId:D}/entries";
        return GetAsync<HistoryPageDto>(cursor is null ? path : string.Create(CultureInfo.InvariantCulture, $"{path}?cursor={cursor}"),
            cancellationToken);
    }

    public Task<SessionUsageDto> GetUsageAsync(Guid sessionId, Guid? historyId, CancellationToken cancellationToken)
    {
        var path = $"{SessionPath(sessionId)}/usage";
        return GetAsync<SessionUsageDto>(historyId is { } id ? $"{path}?historyId={id:D}" : path, cancellationToken);
    }

    public async Task<ChatTurnDetailDto?> FindTurnAsync(Guid sessionId, Guid requestId, CancellationToken cancellationToken)
    {
        using var response = await httpClient.GetAsync($"{SessionPath(sessionId)}/turns/{requestId:D}", cancellationToken);
        return response.StatusCode == HttpStatusCode.NotFound ? null : await ReadAsync<ChatTurnDetailDto>(response, cancellationToken);
    }

    private static string SessionPath(Guid id) => $"{ApiEndpoints.Sessions}/{id:D}";

    private async Task<T> GetAsync<T>(string path, CancellationToken cancellationToken) where T : class
    {
        using var response = await httpClient.GetAsync(path, cancellationToken);
        return await ReadAsync<T>(response, cancellationToken);
    }

    private static async Task<T> ReadAsync<T>(HttpResponseMessage response, CancellationToken cancellationToken) where T : class
    {
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<T>(cancellationToken)
            ?? throw new JsonException("The session API did not return a response body.");
    }
}
