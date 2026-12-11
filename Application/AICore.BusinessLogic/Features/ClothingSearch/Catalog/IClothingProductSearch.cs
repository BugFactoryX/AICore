namespace AICore.BusinessLogic.Features.ClothingSearch.Catalog;

public interface IClothingProductSearch
{
    Task<ClothingCatalogRevisionDto?> GetRevisionAsync(CancellationToken cancellationToken);
    Task<IReadOnlyList<ClothingFacet>> GetFacetsAsync(CancellationToken cancellationToken);
    Task<IReadOnlyList<ClothingProduct>> FindAsync(IReadOnlyList<ExtractionConditionDto> conditions, CancellationToken cancellationToken);
}
