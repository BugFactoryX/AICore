namespace IACore.Localization.Resources;

public static class Messages
{
    private static readonly ResourceManager Resource = new(typeof(Messages));

    public static string Get(string key, params object[] arguments)
    {
        var text = GetForCulture(key, CultureInfo.CurrentUICulture);
        return arguments.Length == 0 ? text : string.Format(CultureInfo.CurrentCulture, text, arguments);
    }

    public static string GetForCulture(string key, CultureInfo culture) =>
        Resource.GetString(key, culture) ?? throw new InvalidOperationException($"Missing localization resource '{key}'.");
}
