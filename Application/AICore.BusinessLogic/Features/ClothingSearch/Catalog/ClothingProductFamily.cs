namespace AICore.BusinessLogic.Features.ClothingSearch.Catalog;

public sealed record ClothingProductFamily(string ProductId, string ProductName, string Description, string Brand,
    string Category, string ProductType, string Audience, string Material, string Fit, string Season,
    string Style, string Pattern, decimal Rating, int ReviewCount, ClothingProductVariant[] Variants);

public sealed record ClothingProductVariant(string Sku, string Color, string Size, decimal Price, decimal OriginalPrice,
    string Currency, int StockQuantity, bool Availability, bool IsOnSale);
