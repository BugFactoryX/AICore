namespace AICore.Modules.Modules.ClothingSearch;

internal sealed record ClothingSearchResult(ExtractionResponseDto Extraction, IReadOnlyList<ClothingProduct> Products);
