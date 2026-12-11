namespace AICore.Elasticsearch.SeedGenerators;

public interface ISeedGenerator
{
    Task SeedAsync(CancellationToken cancellationToken);
}
