namespace AICore.Elasticsearch.SeedGenerators;

internal static class ClothingIndexMapping
{
    private const string AnalyzedProductType = "text";
    private const int PriceScale = 100;
    private const int RatingScale = 10;
    internal const string LocalSeedMetadata = "aicore_local_seed";
    internal const string LocalSeedRevision = "legacy-v1";

    public static TypeMapping Legacy(bool managedLocal = false)
    {
        var properties = new Properties { { ClothingFields.ProductId, new KeywordProperty() } };
        foreach (var field in ClothingFields.Filterable)
        {
            var property = new KeywordProperty();
            if (field == ClothingFields.ProductType)
            {
                property.Fields = new Properties { { AnalyzedProductType, new TextProperty() } };
            }

            properties.Add(field, property);
        }

        var mapping = new TypeMapping { Dynamic = DynamicMapping.Strict, Properties = properties };
        if (managedLocal)
        {
            mapping.Meta = new Dictionary<string, object>(StringComparer.Ordinal) { [LocalSeedMetadata] = LocalSeedRevision };
        }

        return mapping;
    }

    public static TypeMapping Advanced(AdvancedClothingSeed catalog) => new()
    {
        Dynamic = DynamicMapping.Strict,
        Meta = new Dictionary<string, object>(StringComparer.Ordinal)
        {
            ["catalog_profile"] = catalog.Profile.ToString(),
            ["generator_version"] = AdvancedClothingSeed.GeneratorVersion,
            ["generator_seed"] = catalog.Seed,
            ["catalog_revision"] = catalog.Revision
        },
        Properties = new Properties
        {
            { Field(nameof(ClothingProductFamily.ProductId)), new KeywordProperty() },
            { Field(nameof(ClothingProductFamily.ProductName)), new TextProperty() },
            { Field(nameof(ClothingProductFamily.Description)), new TextProperty() },
            { Field(nameof(ClothingProductFamily.Brand)), new KeywordProperty() },
            { Field(nameof(ClothingProductFamily.Category)), new KeywordProperty() },
            { Field(nameof(ClothingProductFamily.ProductType)), new KeywordProperty() },
            { Field(nameof(ClothingProductFamily.Audience)), new KeywordProperty() },
            { Field(nameof(ClothingProductFamily.Material)), new KeywordProperty() },
            { Field(nameof(ClothingProductFamily.Fit)), new KeywordProperty() },
            { Field(nameof(ClothingProductFamily.Season)), new KeywordProperty() },
            { Field(nameof(ClothingProductFamily.Style)), new KeywordProperty() },
            { Field(nameof(ClothingProductFamily.Pattern)), new KeywordProperty() },
            { Field(nameof(ClothingProductFamily.Rating)), new ScaledFloatNumberProperty { ScalingFactor = RatingScale } },
            { Field(nameof(ClothingProductFamily.ReviewCount)), new IntegerNumberProperty() },
            {
                Field(nameof(ClothingProductFamily.Variants)), new NestedProperty
                {
                    Dynamic = DynamicMapping.Strict,
                    Properties = new Properties
                    {
                        { Field(nameof(ClothingProductVariant.Sku)), new KeywordProperty() },
                        { Field(nameof(ClothingProductVariant.Color)), new KeywordProperty() },
                        { Field(nameof(ClothingProductVariant.Size)), new KeywordProperty() },
                        { Field(nameof(ClothingProductVariant.Price)), new ScaledFloatNumberProperty { ScalingFactor = PriceScale } },
                        { Field(nameof(ClothingProductVariant.OriginalPrice)), new ScaledFloatNumberProperty { ScalingFactor = PriceScale } },
                        { Field(nameof(ClothingProductVariant.Currency)), new KeywordProperty() },
                        { Field(nameof(ClothingProductVariant.StockQuantity)), new IntegerNumberProperty() },
                        { Field(nameof(ClothingProductVariant.Availability)), new BooleanProperty() },
                        { Field(nameof(ClothingProductVariant.IsOnSale)), new BooleanProperty() }
                    }
                }
            }
        }
    };

    public static void ValidateLegacy(Properties properties)
    {
        foreach (var field in ClothingFields.Filterable.Append(ClothingFields.ProductId))
        {
            if (!properties.TryGetProperty<KeywordProperty>(field, out var keyword)
                || keyword.Index == false || keyword.Normalizer is not null || keyword.IgnoreAbove is < ClothingFields.MaxFacetValueLength
                || (keyword.DocValues is { } docValues && !docValues.Match(enabled => enabled, _ => true))
                || (field == ClothingFields.ProductType && keyword.Fields?.TryGetProperty<TextProperty>(AnalyzedProductType, out _) != true))
            {
                throw new HttpRequestException("The clothing index mapping does not support the catalog fields.");
            }
        }
    }

    private static string Field(string property) => JsonNamingPolicy.CamelCase.ConvertName(property);
}
