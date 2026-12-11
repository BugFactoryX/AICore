namespace AICore.Elasticsearch.SeedGenerators;

public sealed class SeedDataHostedService(ISeedGenerator seedGenerator, ILogger<SeedDataHostedService> logger) : IHostedLifecycleService
{
    public async Task StartingAsync(CancellationToken cancellationToken)
    {
        try
        {
            await seedGenerator.SeedAsync(cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            logger.LogInformation("Elasticsearch seed generation was cancelled.");
            throw;
        }
        catch (Exception exception)
        {
            logger.LogError("Elasticsearch seed generation failed ({FailureType}).", exception.GetType().Name);
            throw;
        }
    }

    public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    public Task StartedAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    public Task StoppingAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    public Task StoppedAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
