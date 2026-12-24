namespace AICore.Elasticsearch.ClothingSearch;

internal static class AdvancedClothingQuery
{
    public const string VariantsPath = "variants";
    public const string MatchedVariants = "matchedVariants";

    private const int InnerHitWindow = 100;
    private const string NameText = "productName";
    private const string DescriptionText = "description";
    private const string SkuField = "variants.sku";
    private const string PriceField = "variants.price";
    private const string RatingField = "rating";
    private const string NameFieldBoost = "^2";

    public static SearchRequest Create(string indexName, ClothingSearchQuery search)
    {
        var (variantConditions, familyConditions) = SplitConditions(search.Criteria.Conditions);
        var variantQuery = Combine(variantConditions);
        var familyQuery = Combine(familyConditions);
        var cheapest = search.Criteria.Sort == ClothingSearchSort.Cheapest;
        var priceSort = search.Criteria.Sort is ClothingSearchSort.Cheapest or ClothingSearchSort.MostExpensive;
        var priceOrder = cheapest ? SortOrder.Asc : SortOrder.Desc;
        var variantRank = priceSort ? SortField(PriceField, priceOrder) : ScoreOrder();
        var nested = new NestedQuery
        {
            Path = VariantsPath,
            Query = variantQuery,
            ScoreMode = ChildScoreMode.Max,
            InnerHits = new InnerHits
            {
                Name = MatchedVariants,
                Size = InnerHitWindow,
                Source = false,
                Sort = [variantRank, SortField(SkuField, SortOrder.Asc)]
            }
        };
        familyQuery.Must ??= new List<Query>();
        familyQuery.Must.Add(nested);

        var order = search.Criteria.Sort switch
        {
            ClothingSearchSort.Cheapest or ClothingSearchSort.MostExpensive => new SortOptions
            {
                Field = new FieldSort
                {
                    Field = PriceField,
                    Order = priceOrder,
                    Mode = cheapest ? SortMode.Min : SortMode.Max,
                    Nested = new NestedSortValue
                    {
                        Path = VariantsPath,
                        Filter = new BoolQuery { Filter = variantQuery.Filter, MustNot = variantQuery.MustNot }
                    }
                }
            },
            ClothingSearchSort.BestRated => SortField(RatingField, SortOrder.Desc),
            ClothingSearchSort.Relevance => ScoreOrder(),
            _ => throw new ArgumentOutOfRangeException(nameof(search))
        };

        return new SearchRequest(indexName)
        {
            Query = familyQuery,
            From = search.Offset,
            Size = ClothingSearchCriteria.PageSize,
            TrackTotalHits = true,
            Sort = [order, SortField(ClothingFields.ProductId, SortOrder.Asc)]
        };
    }

    private static (List<ClothingSearchConditionDto> Variants, List<ClothingSearchConditionDto> Families) SplitConditions(
        ClothingSearchConditionDto[] conditions)
    {
        var variants = new List<ClothingSearchConditionDto>();
        var families = new List<ClothingSearchConditionDto>();
        foreach (var condition in conditions)
        {
            var group = ClothingSearchCriteria.IsVariant(condition.Field) ? variants : families;
            group.Add(condition);
        }

        return (variants, families);
    }

    private static BoolQuery Combine(List<ClothingSearchConditionDto> conditions)
    {
        var required = new List<Query>();
        var text = new List<Query>();
        var preferred = new List<Query>();
        var excluded = new List<Query>();
        foreach (var condition in conditions)
        {
            var clause = Translate(condition);
            var fullText = condition.Match == ClothingSearchMatch.FullText;
            switch (condition.Kind)
            {
                case ExtractionConditionKind.Required when fullText:
                    text.Add(clause);
                    break;
                case ExtractionConditionKind.Required:
                    required.Add(clause);
                    break;
                case ExtractionConditionKind.Preferred:
                    preferred.Add(fullText ? clause : new ConstantScoreQuery { Filter = clause });
                    break;
                case ExtractionConditionKind.Excluded:
                    excluded.Add(clause);
                    break;
                default:
                    throw new ArgumentOutOfRangeException(nameof(conditions));
            }
        }

        if (required.Count == 0)
        {
            required.Add(new MatchAllQuery());
        }

        return new BoolQuery { Filter = required, Must = text, Should = preferred, MustNot = excluded, MinimumShouldMatch = 0 };
    }

    private static Query Translate(ClothingSearchConditionDto condition)
    {
        var name = JsonNamingPolicy.CamelCase.ConvertName(condition.Field.ToString());
        var field = ClothingSearchCriteria.IsVariant(condition.Field) ? $"{VariantsPath}.{name}" : name;
        var ignoreCase = condition.Field == ClothingSearchField.Brand ? (bool?)true : null;
        return condition.Match switch
        {
            ClothingSearchMatch.Boolean when condition.Flag is { } flag => new TermQuery(field, flag),
            ClothingSearchMatch.ExactMatch when condition.Values is [var value] => new TermQuery(field, value) { CaseInsensitive = ignoreCase },
            ClothingSearchMatch.AnyOf when condition.Values is { Length: > 0 } values => new BoolQuery
            {
                MinimumShouldMatch = 1,
                Should = values.Select(value => (Query)new TermQuery(field, value) { CaseInsensitive = ignoreCase }).ToArray()
            },
            ClothingSearchMatch.FullText when condition.Values is [var searchText] => new MultiMatchQuery
            {
                Fields = condition.Field == ClothingSearchField.Text
                    ? new[] { NameText + NameFieldBoost, DescriptionText } : new[] { field },
                Query = searchText,
                Type = TextQueryType.CrossFields,
                Operator = Operator.And
            },
            ClothingSearchMatch.Range => new NumberRangeQuery
            {
                Field = field,
                Gte = !condition.MinimumExclusive && condition.Minimum is { } minimum ? (double)minimum : null,
                Gt = condition.MinimumExclusive && condition.Minimum is { } exclusiveMinimum ? (double)exclusiveMinimum : null,
                Lte = !condition.MaximumExclusive && condition.Maximum is { } maximum ? (double)maximum : null,
                Lt = condition.MaximumExclusive && condition.Maximum is { } exclusiveMaximum ? (double)exclusiveMaximum : null
            },
            _ => throw new ArgumentException("The clothing filter must be validated before translation.", nameof(condition))
        };
    }

    private static SortOptions ScoreOrder() => new() { Score = new ScoreSort { Order = SortOrder.Desc } };

    private static SortOptions SortField(string field, SortOrder order) => new() { Field = new FieldSort { Field = field, Order = order } };
}
