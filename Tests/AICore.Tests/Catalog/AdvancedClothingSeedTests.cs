namespace AICore.Tests.Catalog;

[TestClass]
public sealed class AdvancedClothingSeedTests(TestContext context)
{
    [TestMethod]
    [DataRow(CatalogSeedProfile.Development, 1_000, 10_870, "838eaffba84ca0e0d2c51765bf8c778afa2e8ec3b8d9b26b26d7a2e8380bdb6d")]
    [DataRow(CatalogSeedProfile.Benchmark, 100, 1_084, "f8d6527b928265103df7f9157a8c14669e1472a32c57f5e7f467b6298cee6f65")]
    public void GeneratesDeterministicIndependentCatalogs(CatalogSeedProfile profile, int familyCount, int variantCount, string revision)
    {
        var catalog = AdvancedClothingSeed.Generate(profile, context.CancellationToken);
        var regenerated = AdvancedClothingSeed.Generate(profile, context.CancellationToken);
        var other = AdvancedClothingSeed.Generate(profile == CatalogSeedProfile.Development ? CatalogSeedProfile.Benchmark
            : CatalogSeedProfile.Development, context.CancellationToken);
        var variants = catalog.Products.SelectMany(product => product.Variants).ToArray();
        var brands = catalog.Products.Select(product => product.Brand).Distinct(StringComparer.Ordinal).Count();
        var categories = catalog.Products.Select(product => product.Category).Distinct(StringComparer.Ordinal).Count();
        Assert.HasCount(familyCount, catalog.Products);
        Assert.HasCount(variantCount, variants);
        Assert.HasCount(familyCount, catalog.Products.Select(product => product.ProductId).Distinct(StringComparer.Ordinal));
        Assert.HasCount(variants.Length, variants.Select(variant => variant.Sku).Distinct(StringComparer.Ordinal));
        Assert.IsGreaterThanOrEqualTo(20, brands);
        Assert.AreEqual(5, categories);
        Assert.AreEqual(revision, catalog.Revision);
        Assert.AreEqual(catalog.Revision, regenerated.Revision);
        CollectionAssert.AreEqual(JsonSerializer.SerializeToUtf8Bytes(catalog.Products), JsonSerializer.SerializeToUtf8Bytes(regenerated.Products));
        Assert.AreNotEqual(catalog.Revision, other.Revision);
        Assert.IsEmpty(catalog.Products.Select(product => product.ProductId).Intersect(other.Products.Select(product => product.ProductId), StringComparer.Ordinal));
        CollectionAssert.AreEquivalent(new[] { "férfi", "női", "gyermek", "unisex" },
            catalog.Products.Select(product => product.Audience).Distinct().ToArray());

        var available = variants.Count(variant => variant.Availability);
        var sale = variants.Count(variant => variant.IsOnSale);
        Assert.IsGreaterThan(0, available);
        Assert.IsLessThan(variants.Length, available);
        Assert.IsGreaterThan(0, sale);
        Assert.IsLessThan(variants.Length, sale);
        context.WriteLine(FormattableString.Invariant(
            $"{profile} {catalog.Revision} families={familyCount} variants={variants.Length} brands={brands} categories={categories} price={variants.Min(variant => variant.Price)}-{variants.Max(variant => variant.Price)} original={variants.Min(variant => variant.OriginalPrice)}-{variants.Max(variant => variant.OriginalPrice)} inStock={available} outOfStock={variants.Length - available} sale={sale}"));
        foreach (var category in catalog.Products.GroupBy(product => product.Category))
        {
            var sample = category.First();
            context.WriteLine(JsonSerializer.Serialize(sample with { Variants = [sample.Variants[0]] }, new JsonSerializerOptions(JsonSerializerDefaults.Web)
            {
                Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
            }));
        }
    }

    [TestMethod]
    [DataRow(CatalogSeedProfile.Development)]
    [DataRow(CatalogSeedProfile.Benchmark)]
    public void ProducesCompatibleVariantsAndConsistentPricesAndInventory(CatalogSeedProfile profile)
    {
        var catalog = AdvancedClothingSeed.Generate(profile, context.CancellationToken);
        foreach (var family in catalog.Products)
        {
            var category = family.ProductType switch
            {
                "póló" or "blúz" or "kapucnis pulóver" or "pulóver" => "felsőruházat",
                "farmernadrág" or "szoknya" or "rövidnadrág" => "alsóruházat",
                "esőkabát" or "bélelt télikabát" or "széldzseki" => "kabátok",
                "túracipő" or "vászoncipő" or "sportcipő" or "utcai sportcipő" => "lábbelik",
                "öv" or "kötött sapka" => "kiegészítők",
                _ => throw new AssertFailedException("Unexpected synthetic product type.")
            };
            Assert.AreEqual(category, family.Category);
            Assert.IsTrue(family.Rating is >= 1m and <= 5m);
            Assert.IsGreaterThan(0, family.ReviewCount);
            Assert.HasCount(2, family.Variants.Select(variant => variant.Color).Distinct(StringComparer.Ordinal));
            Assert.HasCount(family.Variants.Length, family.Variants.Select(variant => (variant.Color, variant.Size)).Distinct());
            foreach (var variant in family.Variants)
            {
                Assert.AreEqual("HUF", variant.Currency);
                Assert.IsTrue(variant.Price > 0 && variant.Price <= variant.OriginalPrice);
                Assert.AreEqual(variant.Price < variant.OriginalPrice, variant.IsOnSale);
                Assert.IsGreaterThanOrEqualTo(0, variant.StockQuantity);
                Assert.AreEqual(variant.StockQuantity > 0, variant.Availability);
                if (category == "lábbelik")
                {
                    Assert.IsTrue(int.TryParse(variant.Size, CultureInfo.InvariantCulture, out var size));
                    Assert.IsTrue(family.Audience == "gyermek" ? size is >= 28 and <= 35 : size is >= 36 and <= 45);
                }
                else if (family.Audience == "gyermek")
                {
                    CollectionAssert.Contains(new[] { "104", "116", "128", "140", "152" }, variant.Size);
                }
            }
        }
    }

    [TestMethod]
    public void SerializesStrictNestedVariantMappingWithTheSeedRevision()
    {
        var catalog = AdvancedClothingSeed.Generate(CatalogSeedProfile.Benchmark, context.CancellationToken);
        var settings = new ElasticsearchClientSettings(new Uri("https://127.0.0.1:9201"));
        var client = new ElasticsearchClient(settings);
        using var wire = JsonDocument.Parse(client.RequestResponseSerializer.SerializeToString(ClothingIndexMapping.Advanced(catalog)));
        var mapping = wire.RootElement;
        var metadata = mapping.GetProperty("_meta");
        Assert.AreEqual(catalog.Revision, metadata.GetProperty("catalog_revision").GetString());
        Assert.AreEqual(AdvancedClothingSeed.GeneratorVersion, metadata.GetProperty("generator_version").GetInt32());
        Assert.AreEqual("strict", mapping.GetProperty("dynamic").GetString());
        var fields = mapping.GetProperty("properties");
        Assert.AreEqual("text", fields.GetProperty("productName").GetProperty("type").GetString());
        Assert.AreEqual("text", fields.GetProperty("description").GetProperty("type").GetString());
        Assert.AreEqual("keyword", fields.GetProperty("productId").GetProperty("type").GetString());
        Assert.AreEqual("scaled_float", fields.GetProperty("rating").GetProperty("type").GetString());
        var variants = fields.GetProperty("variants");
        Assert.AreEqual("nested", variants.GetProperty("type").GetString());
        Assert.AreEqual("strict", variants.GetProperty("dynamic").GetString());
        var variantFields = variants.GetProperty("properties");
        Assert.IsFalse(fields.TryGetProperty("color", out _));
        Assert.IsFalse(fields.TryGetProperty("price", out _));
        foreach (var (field, type) in new (string, string)[]
        {
            ("sku", "keyword"), ("color", "keyword"), ("size", "keyword"), ("price", "scaled_float"),
            ("originalPrice", "scaled_float"), ("currency", "keyword"), ("stockQuantity", "integer"),
            ("availability", "boolean"), ("isOnSale", "boolean")
        })
        {
            Assert.AreEqual(type, variantFields.GetProperty(field).GetProperty("type").GetString(), field);
        }
    }
}
