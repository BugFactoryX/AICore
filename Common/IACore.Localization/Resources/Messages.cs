namespace IACore.Localization.Resources;

public static class Messages
{
    private static readonly ResourceManager Resource = new(typeof(Messages));

    public static string Get(string key, params object[] arguments)
    {
        var text = Resource.GetString(key, CultureInfo.CurrentUICulture)
            ?? throw new InvalidOperationException($"Missing localization resource '{key}'.");
        return arguments.Length == 0 ? text : string.Format(CultureInfo.CurrentCulture, text, arguments);
    }
}
