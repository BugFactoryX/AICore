namespace AICore.Contracts.Models.Clothing;

public enum ClothingSearchOutcome
{
    Conversation,
    Clarification,
    InvalidCriteria,
    PageUnavailable,
    StalePage
}

public enum ClothingSearchField
{
    Text,
    ProductName,
    Description,
    Brand,
    Category,
    ProductType,
    Audience,
    Material,
    Fit,
    Season,
    Style,
    Pattern,
    Rating,
    ReviewCount,
    Color,
    Size,
    Price,
    OriginalPrice,
    Currency,
    StockQuantity,
    Availability,
    IsOnSale
}

public enum ClothingSearchMatch
{
    ExactMatch,
    AnyOf,
    Range,
    Boolean,
    FullText
}

public enum ClothingSearchSort
{
    Relevance,
    Cheapest,
    MostExpensive,
    BestRated
}

public sealed record ClothingSearchConditionDto(ClothingSearchField Field, ExtractionConditionKind Kind, ClothingSearchMatch Match,
    string[]? Values = null, decimal? Minimum = null, decimal? Maximum = null, bool? Flag = null,
    bool MinimumExclusive = false, bool MaximumExclusive = false);

public sealed record ClothingSearchCriteriaDto(ClothingSearchConditionDto[] Conditions, ClothingSearchSort Sort);

public sealed record ClothingSearchVariantDto(string Sku, string Color, string Size, decimal Price, decimal OriginalPrice,
    string Currency, int StockQuantity, bool Availability, bool IsOnSale);

public sealed record ClothingSearchProductDto(string ProductId, string ProductName, string Brand, decimal Rating, int ReviewCount,
    ClothingSearchVariantDto[] Variants);

public sealed record ClothingSearchPageDto(ClothingSearchCriteriaDto Criteria, ClothingCatalogRevisionDto CatalogRevision,
    ClothingSearchProductDto[] Products, long Total, int Offset, int PageSize)
{
    public const int CurrentVersion = 2;
    public const string NextPageCommand = "/next";

    public int Version { get; init; } = CurrentVersion;
    public bool HasNextPage => Offset + Products.Length < Total;
}
