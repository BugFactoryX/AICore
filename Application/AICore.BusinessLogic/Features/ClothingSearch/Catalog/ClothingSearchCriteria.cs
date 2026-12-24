namespace AICore.BusinessLogic.Features.ClothingSearch.Catalog;

public static class ClothingSearchCriteria
{
    public const int MaximumConditions = 20;
    public const int MaximumAlternatives = 8;
    public const int PageSize = 10;
    public const string CatalogCurrency = "HUF";

    private const int MaximumValueLength = 128;
    private const decimal MaximumRating = 5m;

    public static bool IsVariant(ClothingSearchField field) => field is ClothingSearchField.Color or ClothingSearchField.Size
        or ClothingSearchField.Price or ClothingSearchField.OriginalPrice or ClothingSearchField.Currency or ClothingSearchField.StockQuantity
        or ClothingSearchField.Availability or ClothingSearchField.IsOnSale;

    public static ClothingSearchConditionDto? Normalize(ClothingSearchConditionDto condition)
    {
        if (!Enum.IsDefined(condition.Field) || !Enum.IsDefined(condition.Kind))
        {
            return null;
        }

        var field = condition.Field;
        if (field is ClothingSearchField.Availability or ClothingSearchField.IsOnSale)
        {
            return condition is
            {
                Match: ClothingSearchMatch.Boolean, Flag: not null, Values: null, Minimum: null, Maximum: null,
                MinimumExclusive: false, MaximumExclusive: false
            } ? condition : null;
        }

        if (field is ClothingSearchField.Rating or ClothingSearchField.ReviewCount or ClothingSearchField.Price
            or ClothingSearchField.OriginalPrice or ClothingSearchField.StockQuantity)
        {
            return ValidRange(condition) ? condition : null;
        }

        if (condition is not
            {
                Flag: null, Minimum: null, Maximum: null, MinimumExclusive: false, MaximumExclusive: false,
                Values: { Length: > 0 and <= MaximumAlternatives } values
            })
        {
            return null;
        }

        var textField = field is ClothingSearchField.Text or ClothingSearchField.ProductName or ClothingSearchField.Description;
        if (textField && (condition.Match != ClothingSearchMatch.FullText || values.Length != 1)
            || !textField && condition.Match is not (ClothingSearchMatch.ExactMatch or ClothingSearchMatch.AnyOf)
            || condition.Match == ClothingSearchMatch.ExactMatch && values.Length != 1)
        {
            return null;
        }

        var normalized = new List<string>(values.Length);
        foreach (var value in values)
        {
            if (string.IsNullOrWhiteSpace(value) || value.Length > MaximumValueLength || value.Any(char.IsControl))
            {
                return null;
            }

            string token;
            try
            {
                token = value.Trim().Normalize();
            }
            catch (ArgumentException)
            {
                return null;
            }

            token = field switch
            {
                ClothingSearchField.Size or ClothingSearchField.Currency => token.ToUpperInvariant(),
                _ when textField => token,
                _ => token.ToLowerInvariant()
            };
            if (field == ClothingSearchField.Currency && token != CatalogCurrency)
            {
                return null;
            }

            if (!normalized.Contains(token, StringComparer.Ordinal))
            {
                normalized.Add(token);
            }
        }

        return condition with { Values = normalized.ToArray() };
    }

    private static bool ValidRange(ClothingSearchConditionDto condition)
    {
        if (condition is not { Match: ClothingSearchMatch.Range, Values: null, Flag: null }
            || (condition.Minimum is null && condition.Maximum is null)
            || (condition.MinimumExclusive && condition.Minimum is null) || (condition.MaximumExclusive && condition.Maximum is null)
            || condition.Minimum is < 0 || condition.Maximum is < 0
            || condition.Minimum > condition.Maximum
            || (condition.Minimum == condition.Maximum && (condition.MinimumExclusive || condition.MaximumExclusive)))
        {
            return false;
        }

        if (condition.Field == ClothingSearchField.Rating)
        {
            return condition.Minimum is not > MaximumRating && condition.Maximum is not > MaximumRating;
        }

        return condition.Field is not (ClothingSearchField.ReviewCount or ClothingSearchField.StockQuantity)
            || ValidCount(condition.Minimum) && ValidCount(condition.Maximum);
    }

    private static bool ValidCount(decimal? value) => value is not { } count || (count <= int.MaxValue && decimal.Truncate(count) == count);
}
