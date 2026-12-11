namespace AICore.Console.Chat;

internal sealed class ChatPage(ChatHubClient chatHubClient)
{
    private const string HelpCommand = "/help";
    private const string SummaryCommand = "/metrics";
    private const string DetailsCommand = "/details";
    private const string HistoryCommand = "/history";
    private const string NewCommand = "/new";
    private const string ExitCommand = "/exit";
    private const string EscapedSlash = "//";
    private static readonly TimeSpan RefreshInterval = TimeSpan.FromMilliseconds(80);

    public async Task RunAsync(ActiveModuleDto module, CancellationToken cancellationToken)
    {
        var terminal = AnsiConsole.Console;
        var screen = new ChatScreen(terminal, module);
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

                if (screen.Scroll(pressed))
                {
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

                if (screen.View != ChatView.Conversation)
                {
                    if (pressed.Key == ConsoleKey.Escape)
                    {
                        screen.Show(ChatView.Conversation);
                        Refresh();
                    }

                    continue;
                }

                var input = pressed.Key == ConsoleKey.Enter ? screen.TakeDraft() : null;
                var command = pressed.Key switch
                {
                    ConsoleKey.F1 => HelpCommand,
                    ConsoleKey.F2 => SummaryCommand,
                    ConsoleKey.F3 => DetailsCommand,
                    ConsoleKey.F4 => HistoryCommand,
                    ConsoleKey.F5 => NewCommand,
                    ConsoleKey.Escape => ExitCommand,
                    _ => input?.Trim().ToLowerInvariant()
                };

                switch (command)
                {
                    case ExitCommand:
                        return;
                    case HelpCommand:
                        screen.Show(ChatView.Help);
                        break;
                    case SummaryCommand:
                        screen.Show(ChatView.Summary);
                        break;
                    case DetailsCommand:
                        screen.Show(ChatView.Details);
                        break;
                    case HistoryCommand:
                        screen.Show(ChatView.History);
                        break;
                    case NewCommand:
                        screen.ClearConversation();
                        break;
                    case null:
                        if (!screen.EditDraft(pressed))
                        {
                            continue;
                        }

                        break;
                    case "":
                        screen.Warn(LocalizationKeys.EmptyPrompt);
                        break;
                    default:
                        if (input is not { } prompt)
                        {
                            continue;
                        }

                        var leading = prompt.TrimStart();
                        if (leading.StartsWith(EscapedSlash, StringComparison.Ordinal))
                        {
                            prompt = prompt.Remove(prompt.Length - leading.Length, 1);
                        }
                        await SendAsync(terminal, live, screen, new ChatRequestDto(prompt) { ModuleId = module.ModuleId },
                            cancellationToken);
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

    private async Task SendAsync(IAnsiConsole terminal, LiveDisplayContext live, ChatScreen screen, ChatRequestDto request,
        CancellationToken cancellationToken)
    {
        using var turnCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        screen.BeginTurn(request.Prompt);
        var sending = chatHubClient.ChatAsync(request, turnCancellation.Token);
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
                screen.FinishTurn(ChatTurnStatus.Received, await sending);
            }
            catch (OperationCanceledException) when (turnCancellation.IsCancellationRequested)
            {
                cancellationToken.ThrowIfCancellationRequested();
                screen.FinishTurn(ChatTurnStatus.Cancelled);
            }
            catch (TimeoutException)
            {
                screen.FinishTurn(ChatTurnStatus.ConnectionTimedOut);
            }
            catch (Exception exception) when (exception is HttpRequestException or JsonException or IOException
                or InvalidOperationException or HubException or WebSocketException or OperationCanceledException)
            {
                screen.FinishTurn(ChatTurnStatus.ConnectionFailed);
            }
        }
    }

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
