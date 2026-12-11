namespace AICore.BusinessLogic.Features.ClothingSearch.Catalog;

public interface IClothingProductSearch
{
    bool UsesAdvancedCatalog => false;

    Task<ClothingCatalogRevisionDto?> GetRevisionAsync(CancellationToken cancellationToken);
    Task<string?> GetBenchmarkFingerprintAsync(CancellationToken cancellationToken) => Task.FromResult<string?>(null);
    Task<IReadOnlyList<ClothingFacet>> GetFacetsAsync(CancellationToken cancellationToken);
    Task<IReadOnlyList<ClothingProduct>> FindAsync(IReadOnlyList<ExtractionConditionDto> conditions, CancellationToken cancellationToken);

    Task<ClothingSearchPageDto> FindAdvancedAsync(ClothingSearchQuery query, CancellationToken cancellationToken) =>
        throw new NotSupportedException("The selected clothing catalog does not support advanced search.");
}

public sealed record ClothingSearchQuery(ClothingSearchCriteriaDto Criteria, int Offset, ClothingCatalogRevisionDto? ExpectedCatalog = null);

public sealed class ClothingCatalogChangedException() : InvalidOperationException("The clothing catalog changed during the search.");
