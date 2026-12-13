namespace AICore.Configurations;

public sealed class ElasticsearchOptions
{
    public const string SectionName = "Elasticsearch";
    public const string LegacyClothingIndexName = "iacore-clothing-products-v1";
    public const string BenchmarkClothingIndexName = "iacore-clothing-benchmark-v2";

    public bool Enabled { get; set; } = true;
    public Uri? Endpoint { get; set; } = new("http://localhost:9200");
    public string ClusterName { get; set; } = string.Empty;
    public string ClusterUuid { get; set; } = string.Empty;
    public string CertificateSha256 { get; set; } = string.Empty;
    public string AuthenticationType { get; set; } = string.Empty;
    public int RequestTimeoutSeconds { get; set; } = 5;
    public CatalogSeedProfile CatalogSeedProfile { get; set; } = CatalogSeedProfile.Legacy;
    public CatalogSeedProfile CatalogSearchProfile { get; set; } = CatalogSeedProfile.Legacy;
    public ElasticsearchIndicesOptions? Indices { get; set; }
}
