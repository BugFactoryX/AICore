namespace AICore.BusinessLogic.Features.ClothingSearch.Catalog;

public static class ClothingFields
{
    public const string ProductId = "productId";
    public const string Brand = "brand";
    public const string ProductType = "productType";
    public const string Audience = "audience";
    public const string Color = "color";
    public const string Size = "size";
    private const int MaxFacetValueLength = 60;

    public static IReadOnlyList<string> Filterable { get; } = [Brand, ProductType, Audience, Color, Size];

    public static bool IsValidFacetValue([NotNullWhen(true)] string? value) => value is { Length: <= MaxFacetValueLength }
        && !string.IsNullOrWhiteSpace(value) && !value.Any(char.IsControl);
}
