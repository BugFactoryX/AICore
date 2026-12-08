namespace AICore.Console.Menus;

internal sealed class MainMenu(ModulesApiClient modulesApiClient, ChatHubClient chatHubClient)
{
    public async Task RunAsync(CancellationToken cancellationToken)
    {
        var modules = await modulesApiClient.GetActiveModulesAsync(cancellationToken);
        var welcome = Markup.Escape(Messages.Get(LocalizationKeys.Welcome));
        AnsiConsole.Write(new Panel(new Markup($"[bold]AICore[/]\n{welcome}")).Border(BoxBorder.Double));
        AnsiConsole.WriteLine(Messages.Get(LocalizationKeys.ApiStatus, Messages.Get(LocalizationKeys.ApiConnected)));
        if (modules is [var active])
        {
            AnsiConsole.WriteLine(Messages.Get(LocalizationKeys.ActiveModule, active.ModuleId));
            AnsiConsole.WriteLine(Messages.Get(LocalizationKeys.Provider, active.Provider));
            AnsiConsole.WriteLine(Messages.Get(LocalizationKeys.Model, active.ModelId));
        }
        AnsiConsole.WriteLine();

        var menu = new SelectionPrompt<MainMenuOption>()
            .Title($"[bold]{Markup.Escape(Messages.Get(LocalizationKeys.MainMenu))}[/]")
            .UseConverter(option => Messages.Get(option == MainMenuOption.Chat ? LocalizationKeys.Chat : LocalizationKeys.Exit))
            .AddChoices(MainMenuOption.Chat, MainMenuOption.Exit)
            .DefaultValue(MainMenuOption.Chat);
        while (await menu.ShowAsync(AnsiConsole.Console, cancellationToken) == MainMenuOption.Chat)
        {
            var module = modules.Length == 1 ? modules[0] : await new SelectionPrompt<ActiveModuleDto>()
                .Title(Markup.Escape(Messages.Get(LocalizationKeys.SelectModule)))
                .UseConverter(choice => Markup.Escape($"{choice.ModuleId} ({choice.Provider}, {choice.ModelId})"))
                .AddChoices(modules)
                .ShowAsync(AnsiConsole.Console, cancellationToken);
            await ChatAsync(module.ModuleId, cancellationToken);
        }
    }

    private async Task ChatAsync(string moduleId, CancellationToken cancellationToken)
    {
        var emptyPrompt = Messages.Get(LocalizationKeys.EmptyPrompt);
        var input = new TextPrompt<string>(Messages.Get(LocalizationKeys.EnterPrompt))
            .AllowEmpty()
            .ValidationErrorMessage(emptyPrompt)
            .Validate(value => string.IsNullOrWhiteSpace(value)
                ? ValidationResult.Error(emptyPrompt)
                : ValidationResult.Success());
        var prompt = await input.ShowAsync(AnsiConsole.Console, cancellationToken);

        try
        {
            var request = new ChatRequestDto(prompt) { ModuleId = moduleId };
            var answer = await chatHubClient.ChatAsync(request, cancellationToken);
            if (answer.ErrorCode is { } errorCode)
            {
                var key = errorCode switch
                {
                    ChatErrorCode.InvalidPrompt => LocalizationKeys.EmptyPrompt,
                    ChatErrorCode.ProviderTimeout => LocalizationKeys.RequestTimeout,
                    ChatErrorCode.InvalidModule => LocalizationKeys.ChatModuleUnavailable,
                    _ => LocalizationKeys.ChatBackendError
                };
                AnsiConsole.MarkupLine($"[red]{Markup.Escape(Messages.Get(key))}[/]");
                if (answer.CorrelationId is { } correlationId)
                {
                    AnsiConsole.WriteLine(Messages.Get(LocalizationKeys.ChatCorrelationId, correlationId));
                }

                return;
            }

            AnsiConsole.Write(new Panel(new Text(answer.Text)).Header(Messages.Get(LocalizationKeys.Response)).Expand());
        }
        catch (Exception exception) when (exception is HttpRequestException or JsonException
            or IOException or InvalidOperationException or HubException or TimeoutException
            || (exception is OperationCanceledException && !cancellationToken.IsCancellationRequested))
        {
            AnsiConsole.MarkupLine($"[red]{Markup.Escape(Messages.Get(LocalizationKeys.ChatConnectionFailed))}[/]");
        }
    }
}

internal enum MainMenuOption
{
    Exit,
    Chat
}
