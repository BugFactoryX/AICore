namespace AICore.Tests.Catalog;

[TestClass]
public sealed class AdvancedClothingQueryTests(TestContext context)
{
    [TestMethod]
    [DataRow(ClothingSearchSort.Cheapest, "asc", "min")]
    [DataRow(ClothingSearchSort.MostExpensive, "desc", "max")]
    public async Task SortsOnlyByEligibleNestedVariants(ClothingSearchSort sort, string order, string mode)
    {
        using var index = new SyntheticClothingIndex(SeedGenerator.DevelopmentIndexName);
        JsonElement request = default;
        var product = SampleFamily("SYN-01");
        index.SearchReply = body =>
        {
            request = body.Clone();
            return PageResponse(1, [new MatchingFamily(product, [1])]);
        };
        var search = OpenSearch(index);
        var criteria = new ClothingSearchCriteriaDto(
        [
            new(ClothingSearchField.Category, ExtractionConditionKind.Required, ClothingSearchMatch.ExactMatch, ["felsőruházat"]),
            new(ClothingSearchField.Brand, ExtractionConditionKind.Excluded, ClothingSearchMatch.ExactMatch, ["más márka"]),
            new(ClothingSearchField.Color, ExtractionConditionKind.Required, ClothingSearchMatch.AnyOf, ["fekete", "kék"]),
            new(ClothingSearchField.Size, ExtractionConditionKind.Excluded, ClothingSearchMatch.ExactMatch, ["S"]),
            new(ClothingSearchField.Price, ExtractionConditionKind.Required, ClothingSearchMatch.Range, Minimum: 7_000, Maximum: 10_000),
            new(ClothingSearchField.Currency, ExtractionConditionKind.Required, ClothingSearchMatch.ExactMatch, ["HUF"]),
            new(ClothingSearchField.Availability, ExtractionConditionKind.Required, ClothingSearchMatch.Boolean, Flag: true),
            new(ClothingSearchField.IsOnSale, ExtractionConditionKind.Preferred, ClothingSearchMatch.Boolean, Flag: true)
        ], sort);
        var page = await search.FindAdvancedAsync(new ClothingSearchQuery(criteria, 0), context.CancellationToken);

        var root = request.GetProperty("query").GetProperty("bool");
        StringAssert.Contains(root.GetProperty("must_not").GetRawText(), "\"brand\"");
        var nested = NestedClause(root);
        Assert.AreEqual("variants", nested.GetProperty("path").GetString());
        Assert.AreEqual("max", nested.GetProperty("score_mode").GetString());
        var variant = nested.GetProperty("query").GetProperty("bool");
        var filters = variant.GetProperty("filter").GetRawText();
        foreach (var member in new[] { "variants.color", "fekete", "variants.price", "7000", "10000", "variants.currency", "variants.availability" })
        {
            StringAssert.Contains(filters, member);
        }

        var color = variant.GetProperty("filter").EnumerateArray().First().GetProperty("bool");
        Assert.AreEqual(1, color.GetProperty("minimum_should_match").GetInt32());
        Assert.AreEqual(2, color.GetProperty("should").GetArrayLength());
        StringAssert.Contains(variant.GetProperty("must_not").GetRawText(), "variants.size");
        StringAssert.Contains(variant.GetProperty("should").GetRawText(), "variants.isOnSale");
        var productSort = request.GetProperty("sort");
        var priceSort = productSort[0].GetProperty("variants.price");
        Assert.AreEqual(order, priceSort.GetProperty("order").GetString());
        Assert.AreEqual(mode, priceSort.GetProperty("mode").GetString());
        Assert.AreEqual("asc", productSort[1].GetProperty("productId").GetProperty("order").GetString());
        var sortEligibility = priceSort.GetProperty("nested").GetProperty("filter").GetProperty("bool");
        Assert.IsTrue(JsonElement.DeepEquals(variant.GetProperty("filter"), sortEligibility.GetProperty("filter")));
        Assert.IsTrue(JsonElement.DeepEquals(variant.GetProperty("must_not"), sortEligibility.GetProperty("must_not")));
        Assert.IsFalse(sortEligibility.TryGetProperty("should", out _));
        var matching = page.Products.Single().Variants.Single();
        Assert.AreEqual(product.Variants[1].Sku, matching.Sku);
        Assert.AreEqual(7_500m, matching.Price);
    }

    [TestMethod]
    [DataRow(ClothingSearchSort.Relevance, "_score")]
    [DataRow(ClothingSearchSort.BestRated, "rating")]
    public async Task RetainsTextRelevanceAndScoresPreferencesWithoutRequiringThem(ClothingSearchSort sort, string orderField)
    {
        using var index = new SyntheticClothingIndex(SeedGenerator.DevelopmentIndexName);
        JsonElement request = default;
        index.SearchReply = body =>
        {
            request = body.Clone();
            return PageResponse(0, []);
        };
        var page = await OpenSearch(index).FindAdvancedAsync(new ClothingSearchQuery(new ClothingSearchCriteriaDto(
        [
            new(ClothingSearchField.Text, ExtractionConditionKind.Required, ClothingSearchMatch.FullText, ["pamut póló"]),
            new(ClothingSearchField.Brand, ExtractionConditionKind.Preferred, ClothingSearchMatch.ExactMatch, ["minta"]),
            new(ClothingSearchField.Color, ExtractionConditionKind.Preferred, ClothingSearchMatch.ExactMatch, ["fekete"])
        ], sort), 0), context.CancellationToken);

        var root = request.GetProperty("query").GetProperty("bool");
        var text = root.GetProperty("must")[0].GetProperty("multi_match");
        CollectionAssert.AreEqual(new[] { "productName^2", "description" }, text.GetProperty("fields").EnumerateArray().Select(e => e.GetString()).ToArray());
        Assert.AreEqual("pamut póló", text.GetProperty("query").GetString());
        StringAssert.Contains(root.GetProperty("should").GetRawText(), "constant_score");
        var nested = NestedClause(root).GetProperty("query").GetProperty("bool");
        Assert.AreEqual(0, nested.GetProperty("minimum_should_match").GetInt32());
        StringAssert.Contains(nested.GetProperty("should").GetRawText(), "variants.color");
        Assert.IsTrue(request.GetProperty("sort")[0].TryGetProperty(orderField, out _));
        Assert.AreEqual(0L, page.Total);
        Assert.IsEmpty(page.Products);
    }

    [TestMethod]
    public async Task RefusesAStalePageAndARevisionChangeDuringSearch()
    {
        using var index = new SyntheticClothingIndex(SeedGenerator.DevelopmentIndexName) { SequenceNumber = 20 };
        var search = OpenSearch(index);
        var prior = await search.GetRevisionAsync(context.CancellationToken);
        var criteria = new ClothingSearchCriteriaDto([], ClothingSearchSort.Relevance);
        index.SequenceNumber = 21;
        await Assert.ThrowsAsync<ClothingCatalogChangedException>(() => search.FindAdvancedAsync(
            new ClothingSearchQuery(criteria, 10, prior), context.CancellationToken));
        Assert.IsFalse(index.Requests.Exists(entry => entry.Path.EndsWith("/_search", StringComparison.Ordinal)));

        index.SearchReply = _ =>
        {
            index.SequenceNumber = 22;
            return PageResponse(0, []);
        };
        await Assert.ThrowsAsync<ClothingCatalogChangedException>(() => search.FindAdvancedAsync(
            new ClothingSearchQuery(criteria, 0), context.CancellationToken));
    }

    [TestMethod]
    public async Task RefusesAHitWithAnInvalidNestedOffset()
    {
        using var index = new SyntheticClothingIndex(SeedGenerator.DevelopmentIndexName);
        var family = SampleFamily("SYN-01");
        index.SearchReply = _ => PageResponse(1, [new MatchingFamily(family, [family.Variants.Length])]);
        await Assert.ThrowsAsync<HttpRequestException>(() => OpenSearch(index).FindAdvancedAsync(
            new ClothingSearchQuery(new ClothingSearchCriteriaDto([], ClothingSearchSort.Relevance), 0), context.CancellationToken));
    }

    [TestMethod]
    public void NormalizesTypedValuesAndRejectsAnInvalidCurrencyOrRange()
    {
        var size = new ClothingSearchConditionDto(ClothingSearchField.Size, ExtractionConditionKind.Required, ClothingSearchMatch.ExactMatch, [" xl "]);
        var currency = new ClothingSearchConditionDto(ClothingSearchField.Currency, ExtractionConditionKind.Required, ClothingSearchMatch.ExactMatch, ["EUR"]);
        var range = new ClothingSearchConditionDto(ClothingSearchField.Price, ExtractionConditionKind.Required, ClothingSearchMatch.Range,
            Minimum: 7_500, Maximum: 7_500);
        CollectionAssert.AreEqual(new[] { "XL" }, ClothingSearchCriteria.Normalize(size)?.Values);
        Assert.IsNull(ClothingSearchCriteria.Normalize(currency));
        Assert.IsNotNull(ClothingSearchCriteria.Normalize(currency with { Values = ["huf"] }));
        Assert.IsNotNull(ClothingSearchCriteria.Normalize(range));
        Assert.IsNull(ClothingSearchCriteria.Normalize(range with { MaximumExclusive = true }));
        Assert.IsNull(ClothingSearchCriteria.Normalize(range with { Minimum = 8_000 }));
        Assert.IsNull(ClothingSearchCriteria.Normalize(range with { Field = ClothingSearchField.StockQuantity, Minimum = 0.1m }));
    }

    internal static ClothingProductSearch OpenSearch(SyntheticClothingIndex index, string indexName = SeedGenerator.DevelopmentIndexName) =>
        new(index.CreateClient(), indexName, SyntheticClothingIndex.ClusterName, SyntheticClothingIndex.ClusterUuid,
            true, NullLogger<ClothingProductSearch>.Instance, advancedCatalog: true);

    internal static ClothingProductFamily SampleFamily(string id) => new(id, "Minta póló", "Pamut póló", "Minta", "felsőruházat", "póló",
        "férfi", "pamut", "normál", "nyár", "utcai", "egyszínű", 4.2m, 20,
        [
            new($"{id}-01", "kék", "S", 3_000m, 3_000m, "HUF", 0, false, false),
            new($"{id}-02", "fekete", "XL", 7_500m, 9_000m, "HUF", 7, true, true)
        ]);

    internal static object PageResponse(int total, IReadOnlyList<MatchingFamily> matches, string indexName = SeedGenerator.DevelopmentIndexName)
    {
        var hits = matches.Select(match => new
        {
            _index = indexName,
            _id = match.Family.ProductId,
            _source = match.Family,
            inner_hits = new
            {
                matchedVariants = new
                {
                    hits = new
                    {
                        total = new { value = match.Offsets.Length, relation = "eq" },
                        hits = match.Offsets.Select(offset => new
                        {
                            _index = indexName,
                            _id = match.Family.ProductId,
                            _nested = new { field = "variants", offset }
                        }).ToArray()
                    }
                }
            }
        }).ToArray();
        return new
        {
            took = 1,
            timed_out = false,
            _shards = new { total = 1, successful = 1, failed = 0 },
            hits = new { total = new { value = total, relation = "eq" }, hits }
        };
    }

    private static JsonElement NestedClause(JsonElement root)
    {
        var must = root.GetProperty("must");
        var nested = must.ValueKind == JsonValueKind.Array ? must.EnumerateArray().Single(clause => clause.TryGetProperty("nested", out _)) : must;
        return nested.GetProperty("nested");
    }

    internal sealed record MatchingFamily(ClothingProductFamily Family, int[] Offsets);
}
