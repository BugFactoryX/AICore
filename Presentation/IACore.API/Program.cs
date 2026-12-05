using System.Globalization;
using System.Text;
using IACore.API.DependencyInjection;
using IACore.API.Hubs;
using IACore.Localization.Resources;
using Microsoft.AspNetCore.HttpLogging;
using Microsoft.Extensions.Logging;

Console.OutputEncoding = Encoding.UTF8;

try
{
    var configuration = AppSettings.Load();
    var builder = WebApplication.CreateBuilder(new WebApplicationOptions
    {
        Args = args,
        ContentRootPath = AppContext.BaseDirectory
    });
    builder.Services.PostConfigure<LoggerFilterOptions>(options =>
    {
        const string hostingDiagnostics = "Microsoft.AspNetCore.Hosting.Diagnostics";
        const string hubDispatcher = "Microsoft.AspNetCore.SignalR.Internal.DefaultHubDispatcher";
        const string connectionManager = "Microsoft.AspNetCore.Http.Connections.Internal.HttpConnectionManager";
        // Guard every rule, including the fallback when no configured rule matches.
        options.Rules.Insert(0, new LoggerFilterRule(null, null, options.MinLevel, null));
        for (var index = 0; index < options.Rules.Count; index++)
        {
            var rule = options.Rules[index];
            var filter = rule.Filter;
            options.Rules[index] = new LoggerFilterRule(rule.ProviderName, rule.CategoryName, rule.LogLevel,
                (provider, category, level) => !string.Equals(category, hostingDiagnostics, StringComparison.OrdinalIgnoreCase)
                    && (level >= LogLevel.Information || (!string.Equals(category, hubDispatcher, StringComparison.OrdinalIgnoreCase)
                        && !string.Equals(category, connectionManager, StringComparison.OrdinalIgnoreCase)))
                    && (filter is null || filter(provider, category, level)));
        }
    });
    builder.Services.AddHttpLogging(logging =>
    {
        logging.LoggingFields = HttpLoggingFields.RequestMethod | HttpLoggingFields.RequestPath
            | HttpLoggingFields.ResponseStatusCode | HttpLoggingFields.Duration;
        logging.CombineLogs = true;
    });
    ServiceRegistration.Register(builder, configuration);

    await using var app = builder.Build();
    var localization = app.Services.GetRequiredService<IOptionsMonitor<LocalizationSettings>>().CurrentValue;
    try
    {
        var culture = localization.GetCulture();
        CultureInfo.CurrentCulture = culture;
        CultureInfo.CurrentUICulture = culture;
    }
    catch (InvalidDataException)
    {
        Console.Error.WriteLine(Messages.Get(LocalizationKeys.ApiStartupFailed, Messages.Get(LocalizationKeys.InvalidDefaultCulture)));
        return 1;
    }

    var apiAddress = app.Services.GetRequiredService<IOptionsMonitor<ApiSettings>>().CurrentValue.BaseUrl;
    app.UseHttpLogging();
    app.UseWebSockets(new WebSocketOptions { AllowedOrigins = { apiAddress.GetLeftPart(UriPartial.Authority) } });
    app.MapOpenApi();
    app.MapControllers();
    app.MapHub<ChatHub>(ApiEndpoints.ChatHub);
    await app.RunAsync();
    return 0;
}
catch (ActiveModulesConfigurationException exception)
{
    Console.Error.WriteLine(Messages.Get(LocalizationKeys.ApiStartupFailed, Messages.Get(exception.ErrorCode)));
    return 1;
}
catch (Exception exception) when (exception is InvalidOperationException or IOException or InvalidDataException
    or UnauthorizedAccessException or OptionsValidationException)
{
    Console.Error.WriteLine(Messages.Get(LocalizationKeys.ApiStartupFailed, exception.Message));
    return 1;
}
