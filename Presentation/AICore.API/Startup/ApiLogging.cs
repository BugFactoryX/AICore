namespace AICore.API.Startup;

internal static class ApiLogging
{
    private const string HostingDiagnostics = "Microsoft.AspNetCore.Hosting.Diagnostics";
    private const string HubDispatcher = "Microsoft.AspNetCore.SignalR.Internal.DefaultHubDispatcher";
    private const string ConnectionManager = "Microsoft.AspNetCore.Http.Connections.Internal.HttpConnectionManager";

    public static void Register(IServiceCollection services)
    {
        services.PostConfigure<LoggerFilterOptions>(options =>
        {
            // Apply the guard to the default and every provider-specific rule, including configuration reloads.
            options.Rules.Insert(0, new LoggerFilterRule(null, null, options.MinLevel, null));
            for (var index = 0; index < options.Rules.Count; index++)
            {
                var rule = options.Rules[index];
                var filter = rule.Filter;
                options.Rules[index] = new LoggerFilterRule(rule.ProviderName, rule.CategoryName, rule.LogLevel,
                    (provider, category, level) => AllowsDiagnostics(category, level) && (filter is null || filter(provider, category, level)));
            }
        });
        services.AddHttpLogging(logging =>
        {
            logging.LoggingFields = HttpLoggingFields.RequestMethod | HttpLoggingFields.RequestPath
                | HttpLoggingFields.ResponseStatusCode | HttpLoggingFields.Duration;
            logging.CombineLogs = true;
        });
    }

    private static bool AllowsDiagnostics(string? category, LogLevel level)
    {
        if (string.Equals(category, HostingDiagnostics, StringComparison.OrdinalIgnoreCase))
        {
            return level >= LogLevel.Warning;
        }

        return level >= LogLevel.Information
            || (!string.Equals(category, HubDispatcher, StringComparison.OrdinalIgnoreCase)
                && !string.Equals(category, ConnectionManager, StringComparison.OrdinalIgnoreCase));
    }
}
