namespace AICore.LLMClients.Clients.OpenAI.Authentication;

internal sealed class ChatGptSessionStore(string directory)
{
    private const string InvalidSessionMessage = "The local ChatGPT session could not be read.";
    private const UnixFileMode PrivateFile = UnixFileMode.UserRead | UnixFileMode.UserWrite;
    private const UnixFileMode PrivateDirectory = PrivateFile | UnixFileMode.UserExecute;
    // Discovery, token exchange and the bounded local save can outlast an ordinary HTTP request.
    private static readonly TimeSpan LockTimeout = TimeSpan.FromSeconds(75);
    private static readonly TimeSpan LockRetryDelay = TimeSpan.FromMilliseconds(250);

    private static readonly JsonSerializerOptions SessionFormat = new()
    {
        AllowDuplicateProperties = false,
        RespectRequiredConstructorParameters = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    private readonly string _sessionPath = Path.Combine(directory, "session.dat");
    private readonly string _lockPath = Path.Combine(directory, "session.lock");

    public async Task<FileStream> AcquireAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!Path.IsPathFullyQualified(directory)
            || (OperatingSystem.IsWindows() && directory.StartsWith(@"\\", StringComparison.Ordinal)))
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
        }

        LocalDataAccess.ValidateDirectory(directory);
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

            var session = JsonSerializer.Deserialize<ChatGptSession>(bytes, SessionFormat);
            if (session is null || !IsValidSession(session))
            {
                throw new InvalidOperationException(InvalidSessionMessage);
            }

            return session;
        }
        catch (Exception exception) when (exception is CryptographicException or JsonException)
        {
            throw new InvalidOperationException(InvalidSessionMessage);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(bytes);
        }
    }

    public async Task SaveAsync(ChatGptSession session, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        LocalDataAccess.ValidateDirectory(directory);
        if (!IsValidSession(session))
        {
            throw new InvalidOperationException(InvalidSessionMessage);
        }

        var temporaryPath = Path.Combine(directory, $"{Guid.NewGuid():N}.tmp");
        var clearBytes = JsonSerializer.SerializeToUtf8Bytes(session);
        var temporaryCreated = false;
        try
        {
            var bytes = OperatingSystem.IsWindows()
                ? ProtectedData.Protect(clearBytes, null, DataProtectionScope.CurrentUser)
                : clearBytes;
            await using (var file = OpenPrivateFile(temporaryPath, FileMode.CreateNew, FileOptions.Asynchronous | FileOptions.WriteThrough))
            {
                temporaryCreated = true;
                await file.WriteAsync(bytes, cancellationToken);
                await file.FlushAsync(cancellationToken);
            }

            cancellationToken.ThrowIfCancellationRequested();
            LocalDataAccess.ValidateFile(temporaryPath);
            LocalDataAccess.ValidateFile(_sessionPath);
            // The atomic filesystem replacement is synchronous once started.
            File.Move(temporaryPath, _sessionPath, overwrite: true);
            temporaryCreated = false;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(clearBytes);
            if (temporaryCreated)
            {
                File.Delete(temporaryPath);
            }
        }
    }

    private static bool IsValidSession(ChatGptSession session)
    {
        if ((session.HostId is not null && string.IsNullOrWhiteSpace(session.HostId))
            || (session.PendingClientId is not null && string.IsNullOrWhiteSpace(session.PendingClientId))
            || (session.Registration is { } registration
                && (string.IsNullOrWhiteSpace(registration.ClientId) || string.IsNullOrWhiteSpace(registration.Subject))))
        {
            return false;
        }

        return session.Credentials is not { } credentials
            || (session.Registration is not null
                && !string.IsNullOrWhiteSpace(credentials.AccessToken)
                && !string.IsNullOrWhiteSpace(credentials.RefreshToken)
                && !string.IsNullOrWhiteSpace(credentials.IdToken)
                && ChatGptOAuthProtocol.HasPlanPermission(credentials.Scope)
                && credentials.ExpiresAt != default);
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
