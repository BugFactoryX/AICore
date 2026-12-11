namespace AICore.Elasticsearch.SeedGenerators;

internal sealed record AdvancedClothingSeed(CatalogSeedProfile Profile, uint Seed, string Revision, IReadOnlyList<ClothingProductFamily> Products)
{
    public const int GeneratorVersion = 1;

    private const int DevelopmentFamilyCount = 1_000;
    private const int BenchmarkFamilyCount = 100;
    private const uint DevelopmentSeed = 0x4C4F5448;
    private const uint BenchmarkSeed = 0x53454544;
    private const string Currency = "HUF";
    private const int ColorCount = 2;
    private const int PriceStep = 100;
    private const int FullPercent = 100;
    private const int MinimumRatingTenths = 31;
    private const int RatingRange = 20;
    private const decimal RatingScale = 10m;
    private const int StockLimit = 36;
    private const int ReviewLimit = 980;
    private const int SaleFrequency = 3;
    private const int OutOfStockFrequency = 5;

    private static readonly string[] Brands =
    [
        "Alder Thread", "Amber Loom", "Anise Harbor", "Bramble North", "Cedar Spindle", "Cloud Hem",
        "Copper Finch", "Dune Needle", "Elm Current", "Fern & Flint", "Frost Weave", "Hazel Mile",
        "Ivory Alder", "Juniper Arc", "Linden Rise", "Maple Verge", "Moss Meridian", "Opal Ridge",
        "Pebble Loom", "Pine Hour", "Reed Orbit", "Sable Birch", "Spruce Meadow", "Willow Gauge"
    ];
    private static readonly string[] Series = ["Atlas", "Cove", "Drift", "Field", "Grove", "Harbor", "Ridge", "Vale"];
    private static readonly string[] EverydayColors = ["fekete", "sötétkék", "szürke", "bézs", "bordó", "olívazöld"];
    private static readonly string[] BrightColors = ["sárga", "világoskék", "lila", "zöld", "piros", "rózsaszín"];
    private static readonly string[] DenimColors = ["fekete", "sötétkék", "világoskék", "szürke"];
    private static readonly string[] AdultLetters = ["S", "M", "L", "XL", "XXL"];
    private static readonly string[] SmallAdultLetters = ["XS", "S", "M", "L", "XL"];
    private static readonly string[] ChildHeights = ["104", "116", "128", "140", "152"];
    private static readonly int[] Discounts = [15, 20, 25, 30];

    private static readonly ProductTemplate[] Templates =
    [
        new("felsőruházat", "póló", "férfi", "pamut", "egyenes", "nyár", "hétköznapi", "egyszínű", 3_900, 8_900, AdultLetters, EverydayColors),
        new("felsőruházat", "blúz", "női", "viszkóz", "laza", "tavasz–nyár", "irodai", "virágmintás", 6_900, 15_900, SmallAdultLetters, BrightColors),
        new("felsőruházat", "kapucnis pulóver", "gyermek", "pamutkeverék", "egyenes", "ősz–tél", "hétköznapi", "csíkos", 5_900, 11_900, ChildHeights, BrightColors),
        new("felsőruházat", "pulóver", "unisex", "merinógyapjú", "laza", "ősz–tél", "minimalista", "egyszínű", 12_900, 26_900, AdultLetters, EverydayColors),
        new("alsóruházat", "farmernadrág", "férfi", "pamutdenim", "egyenes", "egész év", "hétköznapi", "egyszínű", 8_900, 21_900, ["28", "30", "32", "34", "36", "38"], DenimColors),
        new("alsóruházat", "szoknya", "női", "lenkeverék", "A-vonalú", "tavasz–nyár", "elegáns", "kockás", 7_900, 17_900, ["34", "36", "38", "40", "42"], EverydayColors),
        new("alsóruházat", "rövidnadrág", "gyermek", "pamut", "laza", "nyár", "sportos", "egyszínű", 2_900, 7_900, ChildHeights, BrightColors),
        new("kabátok", "esőkabát", "unisex", "újrahasznosított poliészter", "egyenes", "tavasz–ősz", "túra", "egyszínű", 13_900, 29_900, AdultLetters, EverydayColors),
        new("kabátok", "bélelt télikabát", "női", "poliészter", "karcsúsított", "tél", "városi", "egyszínű", 19_900, 49_900, SmallAdultLetters, EverydayColors),
        new("kabátok", "széldzseki", "gyermek", "poliamid", "egyenes", "tavasz–ősz", "sportos", "színblokkos", 8_900, 18_900, ChildHeights, BrightColors),
        new("lábbelik", "túracipő", "férfi", "nubukbőr", "széles", "tavasz–ősz", "túra", "egyszínű", 15_900, 36_900, ["40", "41", "42", "43", "44", "45"], EverydayColors),
        new("lábbelik", "vászoncipő", "női", "pamutvászon", "normál", "tavasz–nyár", "hétköznapi", "egyszínű", 7_900, 18_900, ["36", "37", "38", "39", "40", "41"], EverydayColors),
        new("lábbelik", "sportcipő", "gyermek", "hálós textil", "normál", "egész év", "sportos", "színblokkos", 6_900, 14_900, ["28", "29", "30", "31", "32", "33", "34", "35"], BrightColors),
        new("lábbelik", "utcai sportcipő", "unisex", "szintetikus bőr", "normál", "egész év", "városi", "egyszínű", 10_900, 25_900, ["37", "38", "39", "40", "41", "42", "43", "44"], EverydayColors),
        new("kiegészítők", "öv", "férfi", "marhabőr", "állítható", "egész év", "elegáns", "egyszínű", 4_900, 10_900, ["85", "90", "95", "100", "105"], EverydayColors),
        new("kiegészítők", "kötött sapka", "unisex", "gyapjúkeverék", "rugalmas", "tél", "hétköznapi", "bordázott", 2_900, 6_900, ["S", "M", "L"], EverydayColors)
    ];

    private static readonly JsonSerializerOptions ProductJson = new(JsonSerializerDefaults.Web)
    {
        AllowDuplicateProperties = false,
        RespectRequiredConstructorParameters = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    public static AdvancedClothingSeed Generate(CatalogSeedProfile profile, CancellationToken cancellationToken)
    {
        var (count, seed, prefix) = profile switch
        {
            CatalogSeedProfile.Development => (DevelopmentFamilyCount, DevelopmentSeed, "DEV"),
            CatalogSeedProfile.Benchmark => (BenchmarkFamilyCount, BenchmarkSeed, "BENCH"),
            _ => throw new ArgumentOutOfRangeException(nameof(profile))
        };
        var products = new List<ClothingProductFamily>(count);
        var random = new SeedSequence(seed);
        var brandOffset = profile == CatalogSeedProfile.Benchmark ? Series.Length : 0;
        for (var ordinal = 0; ordinal < count; ordinal++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var template = Templates[ordinal % Templates.Length];
            var brand = Brands[(ordinal + ordinal / Brands.Length + brandOffset) % Brands.Length];
            var series = Series[random.Next(Series.Length)];
            var productId = FormattableString.Invariant($"{prefix}-{ordinal + 1:D4}");
            var productName = $"{brand} {series} {template.ProductType}";
            var description = $"A {template.ProductType} anyaga {template.Material}, kivitele {template.Pattern}. A termék {template.Style} stílusú, szezonja {template.Season}.";
            var rating = (MinimumRatingTenths + random.Next(RatingRange)) / RatingScale;
            var reviewCount = random.Next(ReviewLimit) + 1;
            var variants = CreateVariants(productId, template, ref random);
            products.Add(new ClothingProductFamily(productId, productName, description, brand, template.Category, template.ProductType,
                template.Audience, template.Material, template.Fit, template.Season, template.Style, template.Pattern, rating, reviewCount, variants));
        }

        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(Encoding.UTF8.GetBytes(FormattableString.Invariant($"{profile}\n{GeneratorVersion}\n{seed}\n")));
        hash.AppendData(JsonSerializer.SerializeToUtf8Bytes(products, ProductJson));
        return new AdvancedClothingSeed(profile, seed, Convert.ToHexStringLower(hash.GetHashAndReset()), products);
    }

    public static bool Matches(ClothingProductFamily expected, JsonElement source)
    {
        try
        {
            var actual = source.Deserialize<ClothingProductFamily>(ProductJson);
            return actual?.Variants is { } variants && expected with { Variants = variants } == actual
                && expected.Variants.SequenceEqual(variants);
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static ClothingProductVariant[] CreateVariants(string productId, ProductTemplate template, ref SeedSequence random)
    {
        var variants = new List<ClothingProductVariant>(ColorCount * template.Sizes.Length);
        var firstColor = random.Next(template.Colors.Length);
        var secondColor = (firstColor + 1 + random.Next(template.Colors.Length - 1)) % template.Colors.Length;
        foreach (var colorIndex in new[] { firstColor, secondColor })
        {
            var color = template.Colors[colorIndex];
            var priceRange = (template.MaximumPrice - template.MinimumPrice) / PriceStep;
            var originalPrice = template.MinimumPrice + random.Next(priceRange + 1) * PriceStep;
            var discount = random.Next(SaleFrequency) == 0 ? Discounts[random.Next(Discounts.Length)] : 0;
            var price = originalPrice * (FullPercent - discount) / FullPercent;
            foreach (var size in template.Sizes)
            {
                var quantity = random.Next(OutOfStockFrequency) == 0 ? 0 : random.Next(StockLimit) + 1;
                var sku = FormattableString.Invariant($"{productId}-{variants.Count + 1:D2}");
                variants.Add(new ClothingProductVariant(sku, color, size, price, originalPrice, Currency,
                    quantity, quantity > 0, price < originalPrice));
            }
        }

        return variants.ToArray();
    }

    private sealed record ProductTemplate(string Category, string ProductType, string Audience, string Material,
        string Fit, string Season, string Style, string Pattern, int MinimumPrice, int MaximumPrice, string[] Sizes, string[] Colors);

    private struct SeedSequence(uint seed)
    {
        // Xorshift32 fixes the sequence independently of framework Random implementations.
        private const int FirstShift = 13;
        private const int SecondShift = 17;
        private const int ThirdShift = 5;
        private uint _state = seed;

        public int Next(int maximum)
        {
            _state ^= _state << FirstShift;
            _state ^= _state >> SecondShift;
            _state ^= _state << ThirdShift;
            return (int)(_state % (uint)maximum);
        }
    }
}
