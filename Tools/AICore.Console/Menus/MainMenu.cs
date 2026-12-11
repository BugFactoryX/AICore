namespace AICore.Console.Menus;

internal sealed class MainMenu(ModulesApiClient modulesApiClient, ChatPage chatPage)
{
    public async Task RunAsync(CancellationToken cancellationToken)
    {
        var modules = await modulesApiClient.GetActiveModulesAsync(cancellationToken);
        var welcome = Markup.Escape(Messages.Get(LocalizationKeys.Welcome));
        AnsiConsole.Write(new Panel(new Markup($"[bold]AICore[/]\n{welcome}")).Border(BoxBorder.Double));
        AnsiConsole.WriteLine(Messages.Get(LocalizationKeys.ApiStatus, Messages.Get(LocalizationKeys.ApiConnected)));
        if (modules is [var active])
        {
            AnsiConsole.WriteLine(ChatScreen.Clean(Messages.Get(LocalizationKeys.ActiveModule, active.ModuleId), singleLine: true));
            AnsiConsole.WriteLine(ChatScreen.Clean(Messages.Get(LocalizationKeys.Provider, active.Provider), singleLine: true));
            AnsiConsole.WriteLine(ChatScreen.Clean(Messages.Get(LocalizationKeys.Model, active.ModelId), singleLine: true));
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
                .UseConverter(choice => Markup.Escape(ChatScreen.Clean($"{choice.ModuleId} ({choice.Provider}, {choice.ModelId})", singleLine: true)))
                .AddChoices(modules)
                .ShowAsync(AnsiConsole.Console, cancellationToken);
            await chatPage.RunAsync(module, cancellationToken);
        }
    }
}

internal enum MainMenuOption
{
    Exit,
    Chat
}
