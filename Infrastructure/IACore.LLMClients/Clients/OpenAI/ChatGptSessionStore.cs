namespace IACore.LLMClients.Clients.OpenAI;

internal sealed class ChatGptSessionStore(string directory)
{
    private const UnixFileMode PrivateFile = UnixFileMode.UserRead | UnixFileMode.UserWrite;
    private const UnixFileMode PrivateDirectory = PrivateFile | UnixFileMode.UserExecute;

    private readonly string _sessionPath = Path.Combine(directory, "session.dat");
    private readonly string _lockPath = Path.Combine(directory, "session.lock");

    public async Task<FileStream> AcquireAsync(CancellationToken cancellationToken)
    {
        if (!Path.IsPathFullyQualified(directory))
        {
            throw new InvalidOperationException("The ChatGPT session requires a local application data directory.");
        }

        if (OperatingSystem.IsWindows())
        {
            Directory.CreateDirectory(directory);
        }
        else
        {
            Directory.CreateDirectory(directory, PrivateDirectory);
            EnsurePrivate(directory, PrivateDirectory);
        }

        for (var attempt = 1; ; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                return OpenPrivateFile(_lockPath, FileMode.OpenOrCreate);
            }
            catch (IOException exception) when (attempt >= 16)
            {
                throw new InvalidOperationException("A helyi ChatGPT-munkamenet tárolója foglalt vagy nem érhető el.", exception);
            }
            catch (IOException)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(250), cancellationToken);
            }
        }
    }

    public async Task<ChatGptSession> ReadAsync(CancellationToken cancellationToken)
    {
        if (!File.Exists(_sessionPath))
        {
            return new ChatGptSession();
        }

        if (!OperatingSystem.IsWindows())
        {
            EnsurePrivate(_sessionPath, PrivateFile);
        }

        var bytes = await File.ReadAllBytesAsync(_sessionPath, cancellationToken);
        try
        {
            if (OperatingSystem.IsWindows())
            {
                bytes = ProtectedData.Unprotect(bytes, null, DataProtectionScope.CurrentUser);
            }

            return JsonSerializer.Deserialize<ChatGptSession>(bytes)
                ?? throw new InvalidOperationException("A helyi ChatGPT-munkamenet nem olvasható.");
        }
        catch (Exception exception) when (exception is CryptographicException or JsonException)
        {
            throw new InvalidOperationException("A helyi ChatGPT-munkamenet nem olvasható.", exception);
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

    [UnsupportedOSPlatform("windows")]
    private static void EnsurePrivate(string path, UnixFileMode allowed)
    {
        if ((File.GetUnixFileMode(path) & ~allowed) != 0 || File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
        {
            throw new InvalidOperationException("A helyi ChatGPT-munkamenethez csak a felhasználó férhet hozzá.");
        }
    }
}
