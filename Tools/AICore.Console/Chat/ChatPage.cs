namespace AICore.Console.Chat;

internal sealed class ChatPage(ChatHubClient chatHubClient, ChatSession session, IAnsiConsole terminal)
{
    private const string HelpCommand = "/help";
    private const string SummaryCommand = "/metrics";
    private const string DetailsCommand = "/details";
    private const string HistoryCommand = "/history";
    private const string NewCommand = "/new";
    private const string ExitCommand = "/exit";
    private const string EscapedSlash = "//";
    private static readonly TimeSpan RefreshInterval = TimeSpan.FromMilliseconds(80);

    public async Task RunAsync(ActiveModuleDto module, SessionDetailDto detail, CancellationToken cancellationToken)
    {
        await session.OpenAsync(detail, cancellationToken);
        var screen = new ChatScreen(terminal, module, session);
        screen.LoadTranscript(resetDraft: true);
        await RecoverAsync(screen, reportRecovery: true, cancellationToken);
        terminal.Clear();
        await terminal.Live(Text.Empty).AutoClear(true).StartAsync(async live =>
        {
            var lastFrame = (Size: screen.Size, State: chatHubClient.State);
            Draw(live, screen, lastFrame.Size, lastFrame.State);
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var key = terminal.Input.IsKeyAvailable() ? terminal.Input.ReadKey(intercept: true) : null;
                if (key is not { } pressed)
                {
                    await Task.Delay(RefreshInterval, cancellationToken);
                    if ((screen.Size, chatHubClient.State) != lastFrame)
                    {
                        Refresh();
                    }

                    continue;
                }

                var loadOlder = screen.View is ChatView.Conversation or ChatView.History && screen.AtTop
                    && session.OlderCursor.HasValue && pressed.Key == ConsoleKey.PageUp;
                if (screen.Scroll(pressed))
                {
                    if (loadOlder)
                    {
                        await UpdateAsync(screen, async () =>
                        {
                            await session.LoadOlderAsync(cancellationToken);
                            screen.LoadTranscript(preserveScroll: true);
                        }, cancellationToken);
                    }

                    Refresh();
                    continue;
                }

                if (IsSystemChord(pressed))
                {
                    continue;
                }

                if (pressed.Key == ConsoleKey.F10)
                {
                    return;
                }

                if (screen.MoveHistoryChoice(pressed.Key))
                {
                    Refresh();
                    continue;
                }

                if (screen.View == ChatView.History && pressed.Key == ConsoleKey.Enter)
                {
                    await UpdateAsync(screen, async () =>
                    {
                        await session.SelectHistoryAsync(screen.HighlightedHistoryId, cancellationToken);
                        screen.LoadTranscript();
                    }, cancellationToken);
                    Refresh();
                    continue;
                }

                if (pressed.Key == ConsoleKey.Escape && screen.View != ChatView.Conversation)
                {
                    screen.Show(ChatView.Conversation);
                    Refresh();
                    continue;
                }

                if (pressed.Key == ConsoleKey.Enter && session.PendingRequestId.HasValue)
                {
                    await RecoverAsync(screen, reportRecovery: true, cancellationToken);
                    if (session.PendingRequestId.HasValue)
                    {
                        Refresh();
                        continue;
                    }
                }

                var input = pressed.Key == ConsoleKey.Enter && screen.View == ChatView.Conversation ? screen.TakeDraft() : null;
                var command = CommandFor(pressed.Key, input);

                switch (command)
                {
                    case ExitCommand:
                        return;
                    case HelpCommand:
                        screen.Show(ChatView.Help);
                        break;
                    case SummaryCommand:
                        screen.Show(ChatView.Summary);
                        await UpdateAsync(screen, () => session.RefreshUsageAsync(cancellationToken), cancellationToken);
                        break;
                    case DetailsCommand:
                        await RecoverAsync(screen, reportRecovery: true, cancellationToken);
                        screen.Show(ChatView.Details);
                        break;
                    case HistoryCommand:
                        screen.Show(ChatView.History);
                        break;
                    case NewCommand:
                        await UpdateAsync(screen, async () =>
                        {
                            await session.CreateAsync(cancellationToken);
                            screen.LoadTranscript(resetDraft: true);
                            screen.Show(ChatView.Conversation);
                            screen.Warn(LocalizationKeys.SessionCreated);
                        }, cancellationToken);
                        break;
                    case null:
                        if (screen.View != ChatView.Conversation || session.Detail.Session.Status != SessionStatus.Active || !screen.EditDraft(pressed))
                        {
                            continue;
                        }

                        break;
                    case "":
                        screen.Warn(LocalizationKeys.EmptyPrompt);
                        break;
                    default:
                        if (input is not { } prompt || session.Detail.Session.Status != SessionStatus.Active)
                        {
                            continue;
                        }

                        var leading = prompt.TrimStart();
                        if (leading.StartsWith(EscapedSlash, StringComparison.Ordinal))
                        {
                            prompt = prompt.Remove(prompt.Length - leading.Length, 1);
                        }
                        await SendAsync(live, screen, session.PrepareRequest(prompt, module.ModuleId), cancellationToken);
                        break;
                }

                Refresh();
            }

            void Refresh()
            {
                lastFrame = (screen.Size, chatHubClient.State);
                Draw(live, screen, lastFrame.Size, lastFrame.State);
            }
        });
    }

    internal static string? CommandFor(ConsoleKey key, string? input = null) => key switch
    {
        ConsoleKey.F1 => HelpCommand,
        ConsoleKey.F2 => SummaryCommand,
        ConsoleKey.F3 => DetailsCommand,
        ConsoleKey.F4 => HistoryCommand,
        ConsoleKey.F5 => NewCommand,
        ConsoleKey.Escape => ExitCommand,
        _ => input?.Trim().ToLowerInvariant()
    };

    private async Task SendAsync(LiveDisplayContext live, ChatScreen screen, ChatRequestDto request,
        CancellationToken cancellationToken)
    {
        using var turnCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        screen.BeginTurn(request.Prompt);
        var sending = chatHubClient.ChatAsync(request, turnCancellation.Token);
        var received = false;
        try
        {
            while (!sending.IsCompleted)
            {
                cancellationToken.ThrowIfCancellationRequested();
                Draw(live, screen, screen.Size, chatHubClient.State);
                await Task.WhenAny(sending, Task.Delay(RefreshInterval, cancellationToken));
                cancellationToken.ThrowIfCancellationRequested();

                while (!sending.IsCompleted && terminal.Input.IsKeyAvailable()
                    && terminal.Input.ReadKey(intercept: true) is { } key)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (screen.Scroll(key))
                    {
                        continue;
                    }

                    if (key.Key == ConsoleKey.Escape && !IsSystemChord(key) && !turnCancellation.IsCancellationRequested)
                    {
                        screen.ShowCancellation();
                        await turnCancellation.CancelAsync();
                    }
                    else if (key.Key == ConsoleKey.F2)
                    {
                        screen.Show(ChatView.Summary);
                        await UpdateAsync(screen, () => session.RefreshUsageAsync(cancellationToken), cancellationToken);
                    }
                }
            }
        }
        finally
        {
            if (!sending.IsCompleted)
            {
                await turnCancellation.CancelAsync();
            }

            try
            {
                var response = await sending;
                received = true;
                screen.FinishTurn(ChatDisplayStatus.Received, response);
            }
            catch (OperationCanceledException) when (turnCancellation.IsCancellationRequested)
            {
                cancellationToken.ThrowIfCancellationRequested();
                screen.FinishTurn(ChatDisplayStatus.Cancelled);
            }
            catch (TimeoutException)
            {
                screen.FinishTurn(ChatDisplayStatus.ConnectionTimedOut);
            }
            catch (Exception exception) when (exception is HttpRequestException or JsonException or IOException
                or InvalidOperationException or HubException or WebSocketException or OperationCanceledException)
            {
                screen.FinishTurn(ChatDisplayStatus.ConnectionFailed);
            }
        }

        await RecoverAsync(screen, reportRecovery: !received, cancellationToken);
    }

    private async Task RecoverAsync(ChatScreen screen, bool reportRecovery, CancellationToken cancellationToken)
    {
        if (session.PendingRequestId is null)
        {
            return;
        }

        try
        {
            var result = await session.RecoverAsync(cancellationToken);
            switch (result)
            {
                case ChatRecovery.Restored:
                    screen.LoadTranscript();
                    screen.Warn(reportRecovery ? LocalizationKeys.SessionRecovered : null);
                    break;
                case ChatRecovery.Pending:
                    screen.Warn(LocalizationKeys.SessionRecoveryPending);
                    break;
                case ChatRecovery.NotFound when reportRecovery:
                    screen.Warn(LocalizationKeys.SessionRecoveryUnknown);
                    break;
            }
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested && IsSessionFailure(exception))
        {
            screen.Warn(LocalizationKeys.SessionRecoveryPending);
        }
    }

    private static async Task UpdateAsync(ChatScreen screen, Func<Task> operation, CancellationToken cancellationToken)
    {
        try
        {
            await operation();
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested && IsSessionFailure(exception))
        {
            screen.Warn(LocalizationKeys.SessionRequestFailed);
        }
    }

    internal static bool IsSessionFailure(Exception exception) => exception is HttpRequestException or JsonException or IOException
        or InvalidDataException or UnauthorizedAccessException or OperationCanceledException;

    private static bool IsSystemChord(ConsoleKeyInfo key)
    {
        const ConsoleModifiers altGr = ConsoleModifiers.Control | ConsoleModifiers.Alt;
        var modifiers = key.Modifiers & altGr;
        return modifiers != 0 && (modifiers != altGr || char.IsControl(key.KeyChar));
    }

    private static void Draw(LiveDisplayContext live, ChatScreen screen, (int Width, int Height) size, HubConnectionState state)
    {
        live.UpdateTarget(screen.Render(state, size.Width, size.Height));
        live.Refresh();
    }
}
