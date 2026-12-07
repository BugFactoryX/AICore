namespace AICore.BusinessLogic.Features.ClothingSearch.Catalog;

public interface IClothingProductSearch
{
    Task<IReadOnlyList<ClothingFacet>> GetFacetsAsync(CancellationToken cancellationToken);
    Task<IReadOnlyList<ClothingProduct>> FindAsync(IReadOnlyList<ExtractionConditionDto> conditions, CancellationToken cancellationToken);
}
