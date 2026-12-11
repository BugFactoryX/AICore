namespace AICore.Configurations;

public static class LocalSessionKey
{
    private const int KeyBytes = 32;
    public const int HexLength = KeyBytes * 2;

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
