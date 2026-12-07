if (args.Length == 0 || args is ["--help"] or ["-h"])
{
    BenchmarkCommands.WriteHelp();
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
        return await BenchmarkCommands.ExecuteAsync(benchmark, args, cancellationToken);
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
