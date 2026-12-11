namespace AICore.LLMClients.Clients.OpenAI;

internal sealed class ChatGptSessionStore(string directory)
{
    private const UnixFileMode PrivateFile = UnixFileMode.UserRead | UnixFileMode.UserWrite;
    private const UnixFileMode PrivateDirectory = PrivateFile | UnixFileMode.UserExecute;
    // Discovery, token exchange and the bounded local save can outlast an ordinary HTTP request.
    private static readonly TimeSpan LockTimeout = TimeSpan.FromSeconds(75);
    private static readonly TimeSpan LockRetryDelay = TimeSpan.FromMilliseconds(250);

    private readonly string _sessionPath = Path.Combine(directory, "session.dat");
    private readonly string _lockPath = Path.Combine(directory, "session.lock");

    public async Task<FileStream> AcquireAsync(CancellationToken cancellationToken)
    {
        if (!Path.IsPathFullyQualified(directory))
        {
            throw new InvalidOperationException("The ChatGPT session requires a local application data directory.");
        }

        LocalDataAccess.ValidateDirectory(directory);
        if (OperatingSystem.IsWindows())
        {
            Directory.CreateDirectory(directory);
        }
        else
        {
            Directory.CreateDirectory(directory, PrivateDirectory);
            LocalDataAccess.ValidateDirectory(directory);
        }

        var started = Stopwatch.GetTimestamp();
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                LocalDataAccess.ValidateFile(_lockPath);
                return OpenPrivateFile(_lockPath, FileMode.OpenOrCreate);
            }
            catch (IOException exception) when (LocalDataAccess.IsSharingViolation(exception))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (Stopwatch.GetElapsedTime(started) >= LockTimeout)
                {
                    throw new TimeoutException("Timed out waiting for the local ChatGPT session lock.", exception);
                }

                await Task.Delay(LockRetryDelay, cancellationToken);
            }
        }
    }

    public async Task<ChatGptSession> ReadAsync(CancellationToken cancellationToken)
    {
        LocalDataAccess.ValidateFile(_sessionPath);
        if (!File.Exists(_sessionPath))
        {
            return new ChatGptSession();
        }

        var bytes = await File.ReadAllBytesAsync(_sessionPath, cancellationToken);
        try
        {
            if (OperatingSystem.IsWindows())
            {
                bytes = ProtectedData.Unprotect(bytes, null, DataProtectionScope.CurrentUser);
            }

            return JsonSerializer.Deserialize<ChatGptSession>(bytes)
                ?? throw new InvalidOperationException("The local ChatGPT session could not be read.");
        }
        catch (Exception exception) when (exception is CryptographicException or JsonException)
        {
            throw new InvalidOperationException("The local ChatGPT session could not be read.", exception);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(bytes);
        }
    }

    public async Task SaveAsync(ChatGptSession session, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var temporaryPath = Path.Combine(directory, $"{Guid.NewGuid():N}.tmp");
        var clearBytes = JsonSerializer.SerializeToUtf8Bytes(session);
        try
        {
            var bytes = OperatingSystem.IsWindows()
                ? ProtectedData.Protect(clearBytes, null, DataProtectionScope.CurrentUser)
                : clearBytes;
            await using (var file = OpenPrivateFile(temporaryPath, FileMode.CreateNew, FileOptions.Asynchronous | FileOptions.WriteThrough))
            {
                await file.WriteAsync(bytes, cancellationToken);
                await file.FlushAsync(cancellationToken);
            }

            cancellationToken.ThrowIfCancellationRequested();
            LocalDataAccess.ValidateFile(_sessionPath);
            // The atomic filesystem replacement is synchronous once started.
            File.Move(temporaryPath, _sessionPath, overwrite: true);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(clearBytes);
            File.Delete(temporaryPath);
        }
    }

    private static FileStream OpenPrivateFile(string path, FileMode mode, FileOptions fileOptions = FileOptions.None)
    {
        var options = new FileStreamOptions { Mode = mode, Access = FileAccess.Write, Share = FileShare.None, Options = fileOptions };
        if (!OperatingSystem.IsWindows())
        {
            options.UnixCreateMode = PrivateFile;
        }

        return new FileStream(path, options);
    }

}
