namespace IACore.Modules.Modules.ClothingSearch.Catalog;

public sealed class ClothingCatalog
{
    private const string Brand = "brand";
    private const string ProductType = "productType";
    private const string Audience = "audience";
    private const string Color = "color";
    private const string Size = "size";

    private static readonly ClothingProduct[] Products =
    [
        new("DEMO-01", "Nike", "póló", "férfi", "fekete", "XL"),
        new("DEMO-02", "Nike", "póló", "férfi", "fekete", "L"),
        new("DEMO-03", "Adidas", "póló", "férfi", "fekete", "XL"),
        new("DEMO-04", "Nike", "kapucnis pulóver", "férfi", "fekete", "XL"),
        new("DEMO-05", "Nike", "póló", "férfi", "fehér", "XL")
    ];

    internal static IReadOnlyList<string> Fields { get; } = [Brand, ProductType, Audience, Color, Size];

    internal static string Vocabulary { get; } = string.Join('\n', Fields.Select(field =>
        $"{field}: {string.Join(", ", Products.Select(product => GetValue(product, field)).Distinct(StringComparer.Ordinal))}"));

    public string GetCatalog() => "| Azonosító | Márka | Termék | Szín | Méret |\n| --- | --- | --- | --- | --- |\n"
        + string.Join('\n', Products.Select(product =>
            $"| {product.Id} | {product.Brand} | {product.Audience} {product.ProductType} | {product.Color} | {product.Size} |"));

    internal static string? GetCanonicalValue(string field, string value) => Products.Select(product => GetValue(product, field))
        .FirstOrDefault(candidate => string.Equals(candidate, value, StringComparison.OrdinalIgnoreCase));

    internal string[] FindMatches(IReadOnlyList<ExtractionConditionDto> conditions) =>
        Products.Where(product => conditions.All(condition => condition.Kind switch
            {
                ExtractionConditionKind.Required => GetValue(product, condition.Field) == condition.Value,
                ExtractionConditionKind.Excluded => GetValue(product, condition.Field) != condition.Value,
                _ => true
            }))
            .OrderByDescending(product => conditions.Count(condition => condition.Kind == ExtractionConditionKind.Preferred
                && GetValue(product, condition.Field) == condition.Value))
            .Select(product => product.Id).ToArray();

    private static string GetValue(ClothingProduct product, string field) => field switch
    {
        Brand => product.Brand,
        ProductType => product.ProductType,
        Audience => product.Audience,
        Color => product.Color,
        Size => product.Size,
        _ => throw new ArgumentOutOfRangeException(nameof(field))
    };
}
