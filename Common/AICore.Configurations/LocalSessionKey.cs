namespace AICore.Configurations;

public static class LocalSessionKey
{
    private const int KeyBytes = 32;
    public const int HexLength = KeyBytes * 2;

    public static void Initialize(LocalDataPaths paths, SessionDataScope scope)
    {
        var path = paths.GetSessionClientKeyFile(scope);
        LocalDataAccess.ValidateDirectory(paths.SecretsDirectory);
        LocalDataAccess.ValidateFile(path);
        if (File.Exists(path))
        {
            return;
        }

        var database = paths.GetSessionDatabaseFile(scope);
        if (File.Exists(database) || File.Exists(database + "-wal") || File.Exists(database + "-shm"))
        {
            if (File.Exists(path))
            {
                LocalDataAccess.ValidateFile(path);
                return;
            }

            throw new InvalidDataException("An existing session database requires its original client key.");
        }

        LocalDataAccess.CreatePrivateDirectory(paths.SecretsDirectory);
        var temporary = Path.Combine(paths.SecretsDirectory, $"{Guid.NewGuid():N}.tmp");
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None };
        if (!OperatingSystem.IsWindows())
        {
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        }

        var key = RandomNumberGenerator.GetBytes(KeyBytes);
        Span<char> hex = stackalloc char[HexLength];
        Span<byte> bytes = stackalloc byte[HexLength];
        var created = false;
        try
        {
            Convert.TryToHexString(key, hex, out _);
            Encoding.ASCII.GetBytes(hex, bytes);
            using (var file = new FileStream(temporary, options))
            {
                created = true;
                file.Write(bytes);
                file.Flush(flushToDisk: true);
            }

            try
            {
                File.Move(temporary, path);
                created = false;
            }
            catch (IOException) when (File.Exists(path))
            {
                // A concurrent first start published the key.
            }

            LocalDataAccess.ValidateFile(path);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
            CryptographicOperations.ZeroMemory(bytes);
            hex.Clear();
            if (created)
            {
                File.Delete(temporary);
            }
        }
    }

    public static byte[] Read(LocalDataPaths paths, SessionDataScope scope)
    {
        var path = paths.GetSessionClientKeyFile(scope);
        LocalDataAccess.ValidateDirectory(paths.SecretsDirectory);
        LocalDataAccess.ValidateFile(path);
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        var length = file.Length;
        if (length is < HexLength or > HexLength + 2)
        {
            throw new InvalidDataException("The local session key must contain 64 hexadecimal characters.");
        }

        Span<byte> bytes = stackalloc byte[HexLength + 2];
        Span<char> hex = stackalloc char[HexLength];
        try
        {
            file.ReadExactly(bytes[..(int)length]);
            var ending = bytes[HexLength..(int)length];
            if (ending is not ([] or [(byte)'\n'] or [(byte)'\r', (byte)'\n'])
                || Encoding.ASCII.GetChars(bytes[..HexLength], hex) != HexLength)
            {
                throw new InvalidDataException("The local session key has an invalid format.");
            }

            return Convert.FromHexString(hex);
        }
        catch (FormatException)
        {
            throw new InvalidDataException("The local session key has an invalid format.");
        }
        finally
        {
            CryptographicOperations.ZeroMemory(bytes);
            hex.Clear();
        }
    }
}
