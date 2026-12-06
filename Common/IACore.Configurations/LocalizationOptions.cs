namespace IACore.Configurations;

public sealed class LocalizationOptions
{
    public const string SectionName = "Localization";

    public string DefaultCulture { get; init; } = "en";

    public CultureInfo GetCulture()
    {
        try
        {
            return CultureInfo.GetCultureInfo(DefaultCulture);
        }
        catch (CultureNotFoundException)
        {
            throw new InvalidDataException("Localization:DefaultCulture is invalid.");
        }
    }
}
