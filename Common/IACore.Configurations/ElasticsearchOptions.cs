namespace IACore.Configurations;

public sealed class ElasticsearchOptions
{
    public const string SectionName = "Elasticsearch";

    public bool Enabled { get; set; }
    public Uri? Endpoint { get; set; }
    public string AuthenticationType { get; set; } = string.Empty;
    public int RequestTimeoutSeconds { get; set; }
    public ElasticsearchIndicesOptions Indices { get; set; } = new();
}
