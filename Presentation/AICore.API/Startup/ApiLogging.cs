namespace AICore.API.Startup;

internal static class ApiLogging
{
    private const string HostingDiagnostics = "Microsoft.AspNetCore.Hosting.Diagnostics";
    private const string HubDispatcher = "Microsoft.AspNetCore.SignalR.Internal.DefaultHubDispatcher";
    private const string ConnectionManager = "Microsoft.AspNetCore.Http.Connections.Internal.HttpConnectionManager";

    public static void Register(WebApplicationBuilder builder)
    {
        var services = builder.Services;
        services.Configure<SimpleConsoleFormatterOptions>(options => options.IncludeScopes = true);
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

        var export = builder.Configuration.GetSection(SentryExportOptions.SectionName).Get<SentryExportOptions>();
        if (export is { Enabled: true } && !string.IsNullOrWhiteSpace(export.Dsn))
        {
            if (!Uri.TryCreate(export.Dsn, UriKind.Absolute, out var address) || address.Scheme != Uri.UriSchemeHttps)
            {
                throw new InvalidOperationException("The enabled Sentry export requires an HTTPS DSN.");
            }

            services.Configure<LoggerFilterOptions>(filter => filter.Rules.Add(new LoggerFilterRule(
                "Sentry", null, LogLevel.Error, (_, category, _) => category == typeof(ChatHub).FullName)));
            builder.Logging.AddSentry(options =>
            {
                options.Dsn = export.Dsn;
                options.MinimumEventLevel = LogLevel.Error;
                options.MinimumBreadcrumbLevel = LogLevel.None;
                options.MaxBreadcrumbs = 0;
                options.SendDefaultPii = false;
                options.EnableLogs = false;
                options.SendClientReports = false;
                options.AutoSessionTracking = false;
                options.TracesSampleRate = 0;
                options.DisableAppDomainUnhandledExceptionCapture();
                options.DisableUnobservedTaskExceptionCapture();
                options.DisableDiagnosticSourceIntegration();
                options.DisableSystemDiagnosticsMetricsIntegration();
                options.SetBeforeSend(KeepChatFailure);
            });
        }
    }

    private static SentryEvent? KeepChatFailure(SentryEvent entry)
    {
        if (entry.Logger != typeof(ChatHub).FullName || entry.Level != SentryLevel.Error
            || entry.Message is not { Message: ChatHub.FailureLogTemplate, Formatted: { } description })
        {
            return null;
        }

        // Export only the application-authored failure message and its correlation ID.
        return new SentryEvent { Level = SentryLevel.Error, Logger = entry.Logger, Message = new SentryMessage { Formatted = description } };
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
