namespace AICore.Console.Sessions;

internal sealed class InteractiveSessionKey(IOptions<LocalDataOptions> options)
{
    public const string Scope = nameof(SessionDataScope.Interactive);

    private readonly Lazy<string> _key = new(() => ReadKey(options.Value));

    public string Value => _key.Value;

    private static string ReadKey(LocalDataOptions options)
    {
        var key = LocalSessionKey.Read(new LocalDataPaths(options), SessionDataScope.Interactive);
        try
        {
            return Convert.ToHexString(key);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
        }
    }
}
