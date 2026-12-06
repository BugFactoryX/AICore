Console.OutputEncoding = Encoding.UTF8;

const string importCommand = "--import-clothing-catalog";
var importCatalog = args.Length > 0 && args[0] == importCommand;
if (importCatalog && (args.Length != 2 || string.IsNullOrWhiteSpace(args[1])))
{
    Console.Error.WriteLine($"Usage: IACore.API {importCommand} <catalog-json-path>");
    return 1;
}

try
{
    var configuration = AppSettings.Load();
    var builder = WebApplication.CreateBuilder(new WebApplicationOptions
    {
        Args = importCatalog ? [] : args,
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
    if (importCatalog)
    {
        if (!app.Services.GetRequiredService<IOptions<ElasticsearchSettings>>().Value.Enabled)
        {
            throw new InvalidOperationException("Elasticsearch clothing catalog import is disabled.");
        }

        return await ImportClothingCatalogAsync(app.Services.GetRequiredService<ClothingCatalogImporter>(), args[1]);
    }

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
    or UnauthorizedAccessException or OptionsValidationException or HttpRequestException or TimeoutException)
{
    Console.Error.WriteLine(importCatalog
        ? $"Clothing catalog import failed. {exception.Message}"
        : Messages.Get(LocalizationKeys.ApiStartupFailed, exception.Message));
    return 1;
}

static async Task<int> ImportClothingCatalogAsync(ClothingCatalogImporter importer, string path)
{
    using var cancellation = new CancellationTokenSource();
    ConsoleCancelEventHandler cancelImport = (_, command) =>
    {
        command.Cancel = true;
        cancellation.Cancel();
    };
    Console.CancelKeyPress += cancelImport;
    try
    {
        var json = new JsonSerializerOptions(JsonSerializerOptions.Strict) { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
        ClothingProduct[] products;
        await using (var catalogFile = File.Open(path, new FileStreamOptions
        {
            Mode = FileMode.Open,
            Access = FileAccess.Read,
            Share = FileShare.Read,
            Options = FileOptions.Asynchronous
        }))
        {
            products = await JsonSerializer.DeserializeAsync<ClothingProduct[]>(catalogFile, json, cancellation.Token)
                ?? throw new InvalidDataException("The clothing catalog must be a JSON array of products.");
        }

        await importer.ImportAsync(products, cancellation.Token);
        Console.WriteLine("Clothing catalog import completed.");
        return 0;
    }
    catch (JsonException)
    {
        Console.Error.WriteLine("The clothing catalog contains invalid product JSON.");
        return 1;
    }
    catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
    {
        return 130;
    }
    finally
    {
        Console.CancelKeyPress -= cancelImport;
    }
}
