namespace IACore.Modules.Modules.ClothingSearch.Catalog;

public interface IClothingProductSearch
{
    Task<IReadOnlyList<ClothingFacet>> GetFacetsAsync(CancellationToken cancellationToken);
    Task<IReadOnlyList<ClothingProduct>> FindAsync(IReadOnlyList<ExtractionConditionDto> conditions, CancellationToken cancellationToken);
}
