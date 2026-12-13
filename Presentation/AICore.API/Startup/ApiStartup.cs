namespace AICore.API.Startup;

internal static class ApiStartup
{
    public static async Task<int> RunAsync(string[] args)
    {
        var command = ApiCommand.Parse(args);
        using var cancellation = new CancellationTokenSource();
        ConsoleCancelEventHandler cancel = (_, eventArgs) =>
        {
            eventArgs.Cancel = true;
            cancellation.Cancel();
        };
        Console.CancelKeyPress += cancel;
        try
        {
            var settings = command.Kind == ApiCommandKind.Serve ? AppSettings.Load() : LoadCommandSettings(command.Kind);
            using var settingsLifetime = settings as IDisposable;
            try
            {
                ApplyCulture(settings);
            }
            catch (InvalidDataException)
            {
                if (command.Kind == ApiCommandKind.Serve)
                {
                    return ReportFailure(command.Kind, Messages.Get(LocalizationKeys.InvalidDefaultCulture));
                }
            }

            if (command.GetUsage() is { } usage)
            {
                Console.Error.WriteLine(usage);
                return 1;
            }

            return command.Kind switch
            {
                ApiCommandKind.Serve when settings is not null => await RunServerAsync(args, command, settings, cancellation.Token),
                ApiCommandKind.PrepareCatalog when settings is not null && command.Catalog is { } catalog =>
                    await PrepareCatalogAsync(settings, catalog, cancellation.Token),
                _ => await RunCommandAsync(command, settings, cancellation.Token)
            };
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            return 130;
        }
        catch (ActiveModulesConfigurationException exception)
        {
            return ReportFailure(command.Kind, Messages.Get(exception.ErrorCode));
        }
        catch (ChatGptAuthenticationException exception)
        {
            return ReportFailure(command.Kind, ChatGptCommands.GetFailureMessage(exception.Error));
        }
        catch (HttpRequestException exception) when (command.Kind == ApiCommandKind.ChatGptModels
            && exception.StatusCode == HttpStatusCode.Unauthorized)
        {
            return ReportFailure(command.Kind, Messages.Get(LocalizationKeys.ChatGptSignInRequired));
        }
        catch (LlmClientException exception) when (command.Kind == ApiCommandKind.ChatGptModels)
        {
            var key = exception.Code switch
            {
                ChatErrorCode.AuthenticationRequired => LocalizationKeys.ChatGptSignInRequired,
                ChatErrorCode.PermissionDenied => LocalizationKeys.ChatPermissionDenied,
                ChatErrorCode.RateLimit => LocalizationKeys.ChatRateLimit,
                ChatErrorCode.InsufficientQuota => LocalizationKeys.ChatInsufficientQuota,
                ChatErrorCode.ProviderTimeout => LocalizationKeys.RequestTimeout,
                ChatErrorCode.ProviderUnavailable => LocalizationKeys.ChatProviderUnavailable,
                _ => LocalizationKeys.RequestFailed
            };
            return ReportFailure(command.Kind, Messages.Get(key));
        }
        catch (OptionsValidationException exception)
        {
            return ReportFailure(command.Kind, string.Join(" ", exception.Failures));
        }
        catch (AggregateException exception) when (exception.InnerExceptions.All(failure => failure is OptionsValidationException))
        {
            var failures = exception.InnerExceptions.Cast<OptionsValidationException>()
                .SelectMany(failure => failure.Failures).Distinct(StringComparer.Ordinal);
            return ReportFailure(command.Kind, string.Join(" ", failures));
        }
        catch (Exception exception) when (exception is OperationCanceledException or TimeoutException)
        {
            var message = command.Kind is ApiCommandKind.Serve or ApiCommandKind.PrepareCatalog
                ? Messages.Get(LocalizationKeys.OperationFailed, exception.GetType().Name)
                : Messages.Get(LocalizationKeys.RequestTimeout);
            return ReportFailure(command.Kind, message);
        }
        catch (Exception exception) when (exception is InvalidOperationException or IOException or InvalidDataException
            or UnauthorizedAccessException or HttpRequestException or JsonException or ArgumentException or FormatException)
        {
            return ReportFailure(command.Kind, Messages.Get(LocalizationKeys.OperationFailed, exception.GetType().Name));
        }
        finally
        {
            Console.CancelKeyPress -= cancel;
        }
    }

    private static async Task<int> RunServerAsync(string[] args, ApiCommand command, IConfiguration settings, CancellationToken cancellationToken)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            Args = args,
            ContentRootPath = AppContext.BaseDirectory
        });
        using var backend = await ChatConfiguration.LoadAsync(cancellationToken);
        ApiLogging.Register(builder);
        ServiceRegistration.Register(builder, settings, backend, command);

        await using var app = builder.Build();
        // Report configuration failures through the startup error path before hosted diagnostics run.
        app.Services.GetRequiredService<IStartupValidator>().Validate();
        var address = app.Services.GetRequiredService<IOptionsMonitor<ApiOptions>>().CurrentValue.BaseUrl;
        app.UseHttpLogging();
        app.UseWebSockets(new WebSocketOptions { AllowedOrigins = { address.GetLeftPart(UriPartial.Authority) } });
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapOpenApi();
        app.MapControllers();
        app.MapHub<ChatHub>(ApiEndpoints.ChatHub);
        var modules = app.Services.GetRequiredService<IReadOnlyList<IChatModule>>();
        app.Logger.LogInformation("Active chat modules ({ModuleCount}): {ModuleIds}.", modules.Count,
            string.Join(", ", modules.Select(module => module.Id)));
        await app.StartAsync(cancellationToken);
        await app.WaitForShutdownAsync(cancellationToken);
        return 0;
    }

    private static async Task<int> PrepareCatalogAsync(IConfiguration settings, CatalogSeedProfile catalog, CancellationToken cancellationToken)
    {
        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { ContentRootPath = AppContext.BaseDirectory });
        ServiceRegistration.RegisterCatalogPreparation(builder, settings, catalog);
        using var host = builder.Build();
        await host.StartAsync(cancellationToken);
        await host.StopAsync();
        return 0;
    }

    private static async Task<int> RunCommandAsync(ApiCommand command, IConfiguration? settings, CancellationToken cancellationToken)
    {
        using var backend = command.Kind == ApiCommandKind.ChatGptModels
            ? await ChatConfiguration.LoadAsync(cancellationToken)
            : null;

        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { ContentRootPath = AppContext.BaseDirectory });
        ServiceRegistration.RegisterCommand(builder, command.Kind, settings, backend);
        using var host = builder.Build();
        return await ChatGptCommands.ExecuteAsync(host.Services, command.Kind, cancellationToken);
    }

    private static IConfigurationRoot? LoadCommandSettings(ApiCommandKind kind)
    {
        try
        {
            return AppSettings.LoadForAdministration();
        }
        catch (Exception exception) when (kind is ApiCommandKind.InvalidChatGpt or ApiCommandKind.RetiredCatalogImport or ApiCommandKind.InvalidCatalog
            && exception is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            // Usage errors can be reported when localized settings are unavailable.
            return null;
        }
    }

    private static void ApplyCulture(IConfiguration? settings)
    {
        var localization = settings?.GetSection(LocalizationOptions.SectionName).Get<LocalizationOptions>() ?? new LocalizationOptions();
        var culture = localization.GetCulture();
        CultureInfo.CurrentCulture = culture;
        CultureInfo.CurrentUICulture = culture;
    }

    private static int ReportFailure(ApiCommandKind kind, string reason)
    {
        var resource = kind is ApiCommandKind.Serve or ApiCommandKind.PrepareCatalog
            ? LocalizationKeys.ApiStartupFailed : LocalizationKeys.ChatGptCommandFailed;
        Console.Error.WriteLine(Messages.Get(resource, reason));
        return 1;
    }
}
