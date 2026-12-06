using IACore.Benchmark.DependencyInjection;

if (args.Length == 0 || args is ["--help"] or ["-h"])
{
    Console.WriteLine("IACore.Benchmark list | run <profileId> [--case <caseId>] [--parallelism <1|2>] | status <runId> | results <runId> | resume <runId>");
    return 0;
}

try
{
    var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings
    {
        ContentRootPath = AppContext.BaseDirectory,
        DisableDefaults = true
    });
    builder.Logging.AddConsole(options => options.LogToStandardErrorThreshold = LogLevel.Trace);
    builder.Logging.SetMinimumLevel(LogLevel.Warning);
    builder.Services.AddBenchmark();

    using var host = builder.Build();
    var cancellationToken = host.Services.GetRequiredService<IHostApplicationLifetime>().ApplicationStopping;
    await host.StartAsync(cancellationToken);
    try
    {
        var benchmark = host.Services.GetRequiredService<BenchmarkRunService>();
        switch (args)
        {
            case ["list"]:
                foreach (var profile in await benchmark.ListBenchmarksAsync(cancellationToken))
                {
                    Console.WriteLine($"{profile.Id}  {profile.ModuleId}  {profile.DatasetId}");
                }
                return 0;
            case ["run", var profileId, .. var options]:
            {
                var request = ParseRunRequest(profileId, options);
                var status = await benchmark.StartBenchmarkAsync(request, cancellationToken);
                return await PrintCompletedAsync(benchmark, status, cancellationToken);
            }
            case ["status", var statusId] when Guid.TryParse(statusId, out var runId):
            {
                var status = await benchmark.GetStatusAsync(runId, cancellationToken);
                Console.WriteLine($"{status.RunId:D} {status.State} {status.Counts.Executed}/{status.Counts.Planned}");
                return 0;
            }
            case ["results", var resultId] when Guid.TryParse(resultId, out var runId):
            {
                var result = await benchmark.GetResultsAsync(runId, cancellationToken);
                Console.Write(BenchmarkReport.ToMarkdown(result));
                return 0;
            }
            case ["resume", var resumeId] when Guid.TryParse(resumeId, out var runId):
            {
                var status = await benchmark.ResumeBenchmarkAsync(runId, cancellationToken);
                return await PrintCompletedAsync(benchmark, status, cancellationToken);
            }
            default:
                throw new BenchmarkRunException(BenchmarkError.InvalidRequest);
        }
    }
    finally
    {
        await host.StopAsync();
    }
}
catch (OperationCanceledException)
{
    Console.Error.WriteLine("Benchmark cancelled.");
    return 130;
}
catch (BenchmarkRunException exception)
{
    Console.Error.WriteLine($"Benchmark error: {exception.Error}.");
    return 1;
}
catch (Exception exception) when (exception is InvalidDataException or IOException or UnauthorizedAccessException
    or InvalidOperationException or OptionsValidationException)
{
    Console.Error.WriteLine("Benchmark could not load its settings or access local storage.");
    return 1;
}

static BenchmarkRunRequestDto ParseRunRequest(string profileId, string[] options)
{
    string? caseId = null;
    int? parallelism = null;
    for (var index = 0; index < options.Length; index += 2)
    {
        if (index + 1 == options.Length)
        {
            throw new BenchmarkRunException(BenchmarkError.InvalidRequest);
        }

        switch (options[index])
        {
            case "--case" when caseId is null:
                caseId = options[index + 1];
                break;
            case "--parallelism" when parallelism is null && int.TryParse(options[index + 1], out var value):
                parallelism = value;
                break;
            default:
                throw new BenchmarkRunException(BenchmarkError.InvalidRequest);
        }
    }

    return new BenchmarkRunRequestDto(Guid.NewGuid(), profileId, caseId, parallelism ?? 1);
}

static async Task<int> PrintCompletedAsync(BenchmarkRunService benchmark, BenchmarkRunStatusDto status, CancellationToken cancellationToken)
{
    Console.WriteLine($"Run ID: {status.RunId:D}");
    var result = await benchmark.WaitForResultAsync(status.RunId, cancellationToken);
    Console.Write(BenchmarkReport.ToMarkdown(result));
    return result.Status.State switch
    {
        BenchmarkRunState.Completed => 0,
        BenchmarkRunState.Cancelled => 130,
        _ => 1
    };
}
