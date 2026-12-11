namespace AICore.Configurations;

public sealed class ElasticsearchOptions
{
    public const string SectionName = "Elasticsearch";

    public bool Enabled { get; set; }
    public Uri? Endpoint { get; set; }
    public string ClusterName { get; set; } = string.Empty;
    public string ClusterUuid { get; set; } = string.Empty;
    public string CertificateSha256 { get; set; } = string.Empty;
    public string AuthenticationType { get; set; } = string.Empty;
    public int RequestTimeoutSeconds { get; set; }
    public CatalogSeedProfile CatalogSeedProfile { get; set; }
    public ElasticsearchIndicesOptions Indices { get; set; } = new();
}
