namespace AICore.Console.Menus;

internal sealed class MainMenu(ModulesApiClient modulesApiClient, SessionApiClient sessions, ChatPage chatPage, IAnsiConsole terminal)
{
    public async Task RunAsync(CancellationToken cancellationToken)
    {
        var modules = await modulesApiClient.GetActiveModulesAsync(cancellationToken);
        var welcome = Markup.Escape(Messages.Get(LocalizationKeys.Welcome));
        terminal.Write(new Panel(new Markup($"[bold]AICore[/]\n{welcome}")).Border(BoxBorder.Double));
        terminal.WriteLine(Messages.Get(LocalizationKeys.ApiStatus, Messages.Get(LocalizationKeys.ApiConnected)));
        if (modules is [var active])
        {
            terminal.WriteLine(ChatScreen.Clean(Messages.Get(LocalizationKeys.ActiveModule, active.ModuleId), singleLine: true));
            terminal.WriteLine(ChatScreen.Clean(Messages.Get(LocalizationKeys.Provider, active.Provider), singleLine: true));
            terminal.WriteLine(ChatScreen.Clean(Messages.Get(LocalizationKeys.Model, active.ModelId), singleLine: true));
        }
        terminal.WriteLine();

        var menu = new SelectionPrompt<MainMenuOption>()
            .Title($"[bold]{Markup.Escape(Messages.Get(LocalizationKeys.MainMenu))}[/]")
            .UseConverter(option => Messages.Get(option switch
            {
                MainMenuOption.NewConversation => LocalizationKeys.SessionNew,
                MainMenuOption.SavedConversations => LocalizationKeys.SessionSaved,
                _ => LocalizationKeys.Exit
            }))
            .AddChoices(MainMenuOption.NewConversation, MainMenuOption.SavedConversations, MainMenuOption.Exit)
            .DefaultValue(MainMenuOption.NewConversation);
        while (true)
        {
            var option = await menu.ShowAsync(terminal, cancellationToken);
            if (option == MainMenuOption.Exit)
            {
                return;
            }

            try
            {
                if (option == MainMenuOption.NewConversation)
                {
                    var created = await sessions.CreateAsync(cancellationToken);
                    await OpenChatAsync(created, modules, cancellationToken);
                }
                else
                {
                    await BrowseAsync(modules, cancellationToken);
                }
            }
            catch (Exception exception) when (!cancellationToken.IsCancellationRequested && ChatPage.IsSessionFailure(exception))
            {
                var key = exception switch
                {
                    HttpRequestException { StatusCode: HttpStatusCode.Conflict } => LocalizationKeys.SessionVersionConflict,
                    HttpRequestException { StatusCode: HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden }
                        or UnauthorizedAccessException or InvalidDataException or FileNotFoundException or DirectoryNotFoundException =>
                        LocalizationKeys.SessionAccessUnavailable,
                    _ => LocalizationKeys.SessionRequestFailed
                };
                terminal.Write(new Text(Messages.Get(key), new Style(Color.Yellow)));
                terminal.WriteLine();
            }
        }
    }

    private async Task BrowseAsync(ActiveModuleDto[] modules, CancellationToken cancellationToken)
    {
        string? cursor = null;
        var previous = new Stack<string?>();
        while (true)
        {
            var page = await sessions.ListAsync(cursor, cancellationToken);
            if (page.Items.Length == 0 && cursor is null)
            {
                terminal.WriteLine(Messages.Get(LocalizationKeys.SessionListEmpty));
                return;
            }

            var choices = page.Items.Select(item => new SessionChoice(SessionNavigation.Open, item)).ToList();
            if (previous.Count > 0)
            {
                choices.Add(new SessionChoice(SessionNavigation.Previous));
            }

            if (page.NextCursor is not null)
            {
                choices.Add(new SessionChoice(SessionNavigation.Next));
            }

            choices.Add(new SessionChoice(SessionNavigation.Back));
            var choice = await new SelectionPrompt<SessionChoice>()
                .Title(Markup.Escape(Messages.Get(LocalizationKeys.SessionSaved)))
                .UseConverter(ChoiceLabel)
                .AddChoices(choices)
                .ShowAsync(terminal, cancellationToken);
            switch (choice.Navigation)
            {
                case SessionNavigation.Open when choice.Session is { } selected:
                    await ManageAsync(selected.SessionId, modules, cancellationToken);
                    cursor = null;
                    previous.Clear();
                    break;
                case SessionNavigation.Next:
                    previous.Push(cursor);
                    cursor = page.NextCursor;
                    break;
                case SessionNavigation.Previous:
                    cursor = previous.Pop();
                    break;
                default:
                    return;
            }
        }
    }

    private async Task ManageAsync(Guid id, ActiveModuleDto[] modules, CancellationToken cancellationToken)
    {
        var detail = await sessions.GetAsync(id, cancellationToken);
        while (true)
        {
            var archived = detail.Session.Status == SessionStatus.Archived;
            var action = await new SelectionPrompt<SessionAction>()
                .Title(Markup.Escape(SessionLabel(detail.Session)))
                .UseConverter(choice => Messages.Get(choice switch
                {
                    SessionAction.Open => LocalizationKeys.SessionOpen,
                    SessionAction.Rename => LocalizationKeys.SessionRename,
                    SessionAction.ChangeState => archived ? LocalizationKeys.SessionReopen : LocalizationKeys.SessionArchive,
                    SessionAction.Delete => LocalizationKeys.SessionDelete,
                    _ => LocalizationKeys.SessionBack
                }))
                .AddChoices(SessionAction.Open, SessionAction.Rename, SessionAction.ChangeState, SessionAction.Delete, SessionAction.Back)
                .ShowAsync(terminal, cancellationToken);
            switch (action)
            {
                case SessionAction.Open:
                    await OpenChatAsync(detail, modules, cancellationToken);
                    return;
                case SessionAction.Rename:
                    var title = await new TextPrompt<string>(Markup.Escape(Messages.Get(LocalizationKeys.SessionTitlePrompt)))
                        .ShowAsync(terminal, cancellationToken);
                    detail = await sessions.UpdateAsync(detail.Session, title, null, cancellationToken);
                    break;
                case SessionAction.ChangeState:
                    detail = await sessions.UpdateAsync(detail.Session, null, archived ? SessionStatus.Active : SessionStatus.Archived,
                        cancellationToken);
                    break;
                case SessionAction.Delete:
                    var question = Markup.Escape(Messages.Get(LocalizationKeys.SessionDeleteConfirm, ChatScreen.Clean(detail.Session.Title, singleLine: true)));
                    var confirm = new ConfirmationPrompt(question) { DefaultValue = false };
                    if (await confirm.ShowAsync(terminal, cancellationToken))
                    {
                        await sessions.DeleteAsync(detail.Session, cancellationToken);
                        return;
                    }

                    break;
                default:
                    return;
            }
        }
    }

    private async Task OpenChatAsync(SessionDetailDto session, ActiveModuleDto[] modules, CancellationToken cancellationToken)
    {
        var recentModule = ChatSession.MostRecentHistory(session)?.LastRoute?.ModuleId;
        var module = modules.Length == 1 ? modules[0] : await new SelectionPrompt<ActiveModuleDto>()
            .Title(Markup.Escape(Messages.Get(LocalizationKeys.SelectModule)))
            .UseConverter(choice => Markup.Escape(ChatScreen.Clean($"{choice.ModuleId} ({choice.Provider}, {choice.ModelId})", singleLine: true)))
            .AddChoices(modules)
            .DefaultValue(modules.FirstOrDefault(candidate => string.Equals(candidate.ModuleId, recentModule, StringComparison.OrdinalIgnoreCase)) ?? modules[0])
            .ShowAsync(terminal, cancellationToken);
        await chatPage.RunAsync(module, session, cancellationToken);
    }

    private static string ChoiceLabel(SessionChoice choice) => Markup.Escape(choice.Session is { } session ? SessionLabel(session) : Messages.Get(choice.Navigation switch
    {
        SessionNavigation.Next => LocalizationKeys.SessionNext,
        SessionNavigation.Previous => LocalizationKeys.SessionPrevious,
        _ => LocalizationKeys.SessionBack
    }));

    private static string SessionLabel(SessionSummaryDto session) => ChatScreen.Clean(
        $"{session.Title} · {ChatMetrics.SessionState(session.Status)} · {session.UpdatedAtUtc.ToLocalTime():g}", singleLine: true);

    private sealed record SessionChoice(SessionNavigation Navigation, SessionSummaryDto? Session = null);

    private enum SessionNavigation
    {
        Open,
        Previous,
        Next,
        Back
    }

    private enum SessionAction
    {
        Open,
        Rename,
        ChangeState,
        Delete,
        Back
    }
}

internal enum MainMenuOption
{
    Exit,
    NewConversation,
    SavedConversations
}
