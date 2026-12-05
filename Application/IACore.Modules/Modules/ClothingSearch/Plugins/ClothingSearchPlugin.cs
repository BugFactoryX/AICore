namespace IACore.Modules.Modules.ClothingSearch.Plugins;

public sealed class ClothingSearchPlugin
{
    public string GetCatalog()
    {
        return """
            | Azonosító | Márka | Termék | Szín | Méret |
            | --- | --- | --- | --- | --- |
            | DEMO-01 | Nike | férfi póló | fekete | XL |
            | DEMO-02 | Nike | férfi póló | fekete | L |
            | DEMO-03 | Adidas | férfi póló | fekete | XL |
            | DEMO-04 | Nike | férfi kapucnis pulóver | fekete | XL |
            | DEMO-05 | Nike | férfi póló | fehér | XL |
            """;
    }
}
