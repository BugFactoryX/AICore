namespace AICore.API.Sessions;

internal sealed class LocalSessionHost(LocalDataPaths paths, IOptions<SessionsOptions> settings, ISessionStore store,
    TimeProvider timeProvider) : IHostedLifecycleService, IDisposable
{
    private readonly Lock _credentialLock = new();
    private byte[]? _key;

    public Task StartingAsync(CancellationToken cancellationToken)
    {
        if (!settings.Value.Enabled)
        {
            return Task.CompletedTask;
        }

        cancellationToken.ThrowIfCancellationRequested();
        LocalSessionKey.Initialize(paths, settings.Value.Scope);
        var key = LocalSessionKey.Read(paths, settings.Value.Scope);
        try
        {
            store.Initialize(timeProvider.GetUtcNow(), cancellationToken);
            lock (_credentialLock)
            {
                _key = key;
            }
        }
        catch
        {
            CryptographicOperations.ZeroMemory(key);
            throw;
        }

        return Task.CompletedTask;
    }

    public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    public Task StartedAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    public Task StoppingAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    public Task StoppedAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public bool Accepts(string? candidate)
    {
        if (candidate is not { Length: LocalSessionKey.HexLength } || !candidate.All(char.IsAsciiHexDigit))
        {
            return false;
        }

        var supplied = Convert.FromHexString(candidate);
        try
        {
            lock (_credentialLock)
            {
                return _key is { } expected && CryptographicOperations.FixedTimeEquals(supplied, expected);
            }
        }
        finally
        {
            CryptographicOperations.ZeroMemory(supplied);
        }
    }

    public void Dispose()
    {
        lock (_credentialLock)
        {
            if (_key is { } key)
            {
                CryptographicOperations.ZeroMemory(key);
                _key = null;
            }
        }
    }
}
