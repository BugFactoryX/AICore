using IACore.Console.DependencyInjection;
using IACore.Console.Menus;

System.Console.OutputEncoding = Encoding.UTF8;
using var shutdown = new CancellationTokenSource();
System.Console.CancelKeyPress += Cancel;

try
{
    await using var services = ServiceRegistration.BuildServiceProvider();
    var culture = services.GetRequiredService<IOptions<LocalizationSettings>>().Value.GetCulture();
    CultureInfo.CurrentCulture = culture;
    CultureInfo.CurrentUICulture = culture;

    await services.GetRequiredService<MainMenu>().RunAsync(shutdown.Token);
    return 0;
}
catch (OperationCanceledException) when (shutdown.IsCancellationRequested)
{
    return 130;
}
catch (Exception exception) when (exception is HttpRequestException or JsonException or OperationCanceledException)
{
    System.Console.Error.WriteLine(Messages.Get(LocalizationKeys.ApiUnavailable));
    return 1;
}
catch (Exception exception) when (exception is InvalidOperationException or NotSupportedException or CultureNotFoundException
    or OptionsValidationException or IOException or InvalidDataException or UnauthorizedAccessException)
{
    System.Console.Error.WriteLine(Messages.Get(LocalizationKeys.StartupFailed));
    return 1;
}
finally
{
    System.Console.CancelKeyPress -= Cancel;
}

void Cancel(object? sender, ConsoleCancelEventArgs eventArgs)
{
    eventArgs.Cancel = true;
    shutdown.Cancel();
}
