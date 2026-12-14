namespace AICore.Console.Chat;

internal sealed class ChatScreen(IAnsiConsole terminal, ActiveModuleDto module, ChatSession session)
{
    private const int NarrowWidth = 64;
    private const int CompactHeight = 19;
    private const int MinimumBubbleWidth = 16;
    private const int PanelInsets = 4;
    private const int ScrollStep = 3;
    private static readonly Color CardBorder = new(66, 100, 127);
    private static readonly Color UserBorder = new(50, 165, 186);
    private static readonly Color AnswerBorder = new(111, 134, 193);
    private static readonly Color Muted = new(168, 187, 207);
    private static readonly Color ActionBackground = new(30, 65, 84);
    private static readonly Regex ListPrefix = new(@"^ {0,6}(?:[-*•]|[0-9]{1,3}[.)]) +", RegexOptions.CultureInvariant);

    private readonly List<ChatTurn> turns = [];
    private readonly List<Segment[]> transcript = [];
    private readonly List<int> turnStarts = [];
    private string draft = string.Empty;
    private int caret;
    private char? highSurrogate;
    private string? noticeKey;
    private ChatTurn? pending;
    private int? firstLine;
    private int scrollBy;
    private int visibleLines = 1;
    private int transcriptWidth;
    private int renderedTurns;
    private int historyChoice;
    private Guid? prependAnchor;
    private int prependOffset;

    public ChatView View { get; private set; }
    public (int Width, int Height) Size => (Math.Max(1, terminal.Profile.Width), Math.Max(1, terminal.Profile.Height));
    public bool AtTop => firstLine == 0 || (firstLine is null && transcript.Count <= visibleLines);
    public Guid HighlightedHistoryId => session.Detail.Histories[historyChoice].HistoryId;

    internal static string Clean(string text, bool singleLine = false)
    {
        var clean = new StringBuilder(text.Length);
        foreach (var character in text.ReplaceLineEndings("\n"))
        {
            if (character == '\t')
            {
                clean.Append("    ");
            }
            else if (character == '\n')
            {
                clean.Append(singleLine ? ' ' : '\n');
            }
            else if (!char.IsControl(character) && (!singleLine || char.GetUnicodeCategory(character) != UnicodeCategory.Format))
            {
                clean.Append(character);
            }
        }

        return clean.ToString();
    }

    public void Show(ChatView view)
    {
        View = view;
        firstLine = view == ChatView.Conversation ? null : 0;
        scrollBy = 0;
        if (view == ChatView.History)
        {
            historyChoice = Math.Max(0, Array.FindIndex(session.Detail.Histories, item => item.HistoryId == session.History.HistoryId));
        }
    }

    public void LoadTranscript(bool resetDraft = false, bool preserveScroll = false)
    {
        if (preserveScroll && firstLine is { } line && turnStarts.Count > 0)
        {
            var index = Math.Max(0, turnStarts.FindLastIndex(start => start <= line));
            prependAnchor = turns[index].RequestId;
            prependOffset = line - turnStarts[index];
        }

        turns.Clear();
        transcript.Clear();
        turnStarts.Clear();
        renderedTurns = 0;
        pending = null;
        foreach (var group in session.Entries.GroupBy(entry => entry.RequestId))
        {
            var user = group.FirstOrDefault(entry => entry.Role == HistoryEntryRole.User);
            var assistant = group.FirstOrDefault(entry => entry.Role == HistoryEntryRole.Assistant);
            var latest = session.LatestTurn?.Receipt.RequestId == group.Key ? session.LatestTurn : null;
            var response = latest?.Response ?? (assistant is null ? null : new ChatResponseDto(assistant.Content));
            turns.Add(new ChatTurn(user is null ? null : Clean(user.Content), (user ?? group.First()).CreatedAtUtc.ToLocalTime(), stored: true)
            {
                RequestId = group.Key,
                Response = response,
                FinishedAt = (assistant?.CreatedAtUtc ?? latest?.Receipt.FinishedAtUtc)?.ToLocalTime()
            });
        }

        firstLine = null;
        if (!preserveScroll)
        {
            scrollBy = 0;
        }
        if (resetDraft)
        {
            draft = string.Empty;
            caret = 0;
            highSurrogate = null;
            noticeKey = null;
        }

        historyChoice = Math.Max(0, Array.FindIndex(session.Detail.Histories, item => item.HistoryId == session.History.HistoryId));
    }

    public void Warn(string? messageKey) => noticeKey = messageKey;

    public bool MoveHistoryChoice(ConsoleKey key)
    {
        if (View != ChatView.History || key is not (ConsoleKey.UpArrow or ConsoleKey.DownArrow))
        {
            return false;
        }

        historyChoice = Math.Clamp(historyChoice + (key == ConsoleKey.UpArrow ? -1 : 1), 0, session.Detail.Histories.Length - 1);
        return true;
    }

    public string TakeDraft()
    {
        var text = draft;
        draft = string.Empty;
        caret = 0;
        highSurrogate = null;
        return text;
    }

    public bool EditDraft(ConsoleKeyInfo key)
    {
        var previousHighSurrogate = highSurrogate;
        highSurrogate = null;
        if (char.IsHighSurrogate(key.KeyChar))
        {
            highSurrogate = key.KeyChar;
            return false;
        }

        if (!char.IsControl(key.KeyChar))
        {
            if (char.IsLowSurrogate(key.KeyChar) && previousHighSurrogate is null)
            {
                return false;
            }

            var inserted = char.IsLowSurrogate(key.KeyChar) && previousHighSurrogate is { } high
                ? new string([high, key.KeyChar]) : key.KeyChar.ToString();
            draft = draft.Insert(caret, inserted);
            caret = DraftBoundaryAtOrAfter(caret + inserted.Length);
            noticeKey = null;
            return true;
        }

        var boundaries = StringInfo.ParseCombiningCharacters(draft);
        var left = boundaries.LastOrDefault(position => position < caret);
        var right = boundaries.FirstOrDefault(position => position > caret, draft.Length);
        switch (key.Key)
        {
            case ConsoleKey.LeftArrow:
                caret = left;
                break;
            case ConsoleKey.RightArrow:
                caret = right;
                break;
            case ConsoleKey.Home or ConsoleKey.UpArrow:
                caret = 0;
                break;
            case ConsoleKey.End or ConsoleKey.DownArrow:
                caret = draft.Length;
                break;
            case ConsoleKey.Backspace when caret > 0:
                draft = draft.Remove(left, caret - left);
                caret = DraftBoundaryAtOrAfter(left);
                break;
            case ConsoleKey.Delete when caret < draft.Length:
                draft = draft.Remove(caret, right - caret);
                caret = DraftBoundaryAtOrAfter(caret);
                break;
            default:
                return false;
        }

        noticeKey = null;
        return true;
    }

    public bool Scroll(ConsoleKeyInfo key)
    {
        if (key.Modifiers == ConsoleModifiers.Control && key.Key is ConsoleKey.Home or ConsoleKey.End)
        {
            firstLine = key.Key == ConsoleKey.Home ? 0 : null;
            scrollBy = 0;
            return true;
        }

        if (key.Key is not (ConsoleKey.PageUp or ConsoleKey.PageDown)
            || key.Modifiers is not (0 or ConsoleModifiers.Shift))
        {
            return false;
        }

        var step = key.Modifiers == ConsoleModifiers.Shift ? ScrollStep : visibleLines;
        scrollBy += key.Key == ConsoleKey.PageUp ? -step : step;
        return true;
    }

    public void BeginTurn(string prompt)
    {
        pending = new ChatTurn(Clean(prompt), DateTimeOffset.Now);
        turns.Add(pending);
        noticeKey = null;
        firstLine = null;
        scrollBy = 0;
    }

    public void ShowCancellation()
    {
        if (pending is { } turn)
        {
            turn.Status = ChatDisplayStatus.Cancelling;
        }
    }

    public void FinishTurn(ChatDisplayStatus status, ChatResponseDto? response = null)
    {
        if (pending is { } turn)
        {
            turn.Timer.Stop();
            turn.Status = status;
            turn.Response = response;
            pending = null;
        }
    }

    public IRenderable Render(HubConnectionState connection, int width, int height)
    {
        // The live display needs a spare row when the terminal moves the cursor after a refresh.
        var budget = Math.Max(1, height - 1);
        var options = RenderOptions.Create(terminal);
        var footer = RenderLines(Footer(width, budget), options, width);
        var headerBudget = Math.Max(0, budget - footer.Length - 1);
        var header = RenderLines(Header(connection, width, budget), options, width).Take(headerBudget).ToArray();
        var bodyBudget = Math.Max(0, budget - header.Length - footer.Length);

        IReadOnlyList<Segment[]> body;
        Segment[][] inProgress = [];
        if (View is ChatView.Conversation or ChatView.History)
        {
            RenderCompletedTurns(width, options);
            body = turns.Count == 0 ? RenderLines(Clip(Messages.Get(LocalizationKeys.ChatEmpty), width, Muted), options, width) : transcript;
            if (pending is { } turn)
            {
                inProgress = RenderLines(Turn(turn, width, showProgress: budget >= 8), options, width);
            }
        }
        else
        {
            body = RenderLines(Subpage(), options, width);
        }

        var rowCount = body.Count + inProgress.Length;
        var showScroll = rowCount > bodyBudget && bodyBudget > 1 && budget >= 8;
        visibleLines = Math.Max(0, bodyBudget - (showScroll ? 1 : 0));
        var lastPage = Math.Max(0, rowCount - visibleLines);
        var start = Math.Clamp((firstLine ?? lastPage) + scrollBy, 0, lastPage);
        firstLine = start < lastPage ? start : null;
        scrollBy = 0;

        var rows = new List<Segment[]>(budget);
        rows.AddRange(header);
        for (var index = start; index < start + visibleLines; index++)
        {
            rows.Add(index < body.Count ? body[index] : index < rowCount ? inProgress[index - body.Count] : []);
        }

        if (showScroll)
        {
            var hint = firstLine is null ? LocalizationKeys.ChatScrollEarlier : LocalizationKeys.ChatScrollLatest;
            rows.AddRange(RenderLines(Clip(Messages.Get(hint), width, Muted), options, width));
        }

        rows.AddRange(footer);
        return new ScreenRows(rows);
    }

    private IRenderable Header(HubConnectionState connection, int width, int height)
    {
        var (label, color) = connection switch
        {
            HubConnectionState.Connected => (LocalizationKeys.ApiConnected, "lime"),
            HubConnectionState.Connecting => (LocalizationKeys.ChatHubConnecting, "yellow"),
            HubConnectionState.Reconnecting => (LocalizationKeys.ChatHubReconnecting, "yellow"),
            _ => (LocalizationKeys.ChatHubDisconnected, "red")
        };
        var contentWidth = Math.Max(1, width - (IsCompact(width, height) ? 0 : PanelInsets));
        var api = $"API {Messages.Get(LocalizationKeys.ApiConnected)}";
        var dot = terminal.Profile.Capabilities.Unicode ? "●" : "*";
        var hubStatus = Ellipsize($"{dot} SignalR {Messages.Get(label)}", contentWidth);
        const string separator = " · ";
        var apiRoom = contentWidth - Cells(hubStatus) - Cells(separator);
        var apiStatus = apiRoom >= Cells(api) ? $"{separator}{Markup.Escape(api)}" : string.Empty;
        var status = new Markup($"[{color}]{Markup.Escape(hubStatus)}[/]{apiStatus}");
        var fields = new[]
        {
            Clean(Messages.Get(LocalizationKeys.ActiveModule, module.ModuleId), singleLine: true),
            Clean(Messages.Get(LocalizationKeys.Provider, module.Provider), singleLine: true),
            Clean(Messages.Get(LocalizationKeys.Model, module.ModelId), singleLine: true)
        };
        var metadata = string.Join("  ·  ", fields);
        var details = Cells(metadata) <= contentWidth || height < 13
            ? Clip(metadata, contentWidth, Muted)
            : (IRenderable)new Rows(fields.Select(field => Clip(field, contentWidth, Muted)));
        var title = View switch
        {
            ChatView.Help => LocalizationKeys.ChatHelp,
            ChatView.Summary => LocalizationKeys.ChatSummary,
            ChatView.Details => LocalizationKeys.ChatDetails,
            ChatView.History => LocalizationKeys.ChatHistory,
            _ => null
        };
        var caption = title is null ? "AICORE / AI CHAT" : $"AICORE / AI CHAT · {Messages.Get(title)}";
        var summary = session.Detail.Session;
        var titleLine = Clean($"{summary.Title} · {ChatMetrics.SessionState(summary.Status)} · {summary.UpdatedAtUtc.ToLocalTime():g}",
            singleLine: true);
        var headerRows = new List<IRenderable> { status, details, Clip(titleLine, contentWidth, Color.Aqua) };
        if (View == ChatView.History && height >= 9)
        {
            var choices = session.Detail.Histories;
            var shown = Math.Min(choices.Length, height >= CompactHeight ? 4 : 2);
            var start = Math.Clamp(historyChoice - shown + 1, 0, choices.Length - shown);
            for (var index = start; index < start + shown; index++)
            {
                var item = choices[index];
                var marker = item.HistoryId == session.History.HistoryId ? "●" : "○";
                var route = item.LastRoute is { } model ? $"{model.ModuleId} / {model.Provider} / {model.ModelId}" : Messages.Get(LocalizationKeys.ChatUnknown);
                var line = $"{(index == historyChoice ? ">" : " ")} {marker} {ChatMetrics.DescribeHistory(item)} · {route} · {item.HistoryId:D}";
                headerRows.Add(Clip(Clean(line, singleLine: true), contentWidth, index == historyChoice ? Color.Aqua : Muted));
            }
        }

        return Card(caption, new Rows(headerRows), width, height);
    }

    private IRenderable Footer(int width, int height)
    {
        if (pending is { } turn)
        {
            var label = Messages.Get(LocalizationKeys.ChatSendControls);
            return ActionBar(height < 8 ? $"{Progress(turn)} · {label}" : label, width);
        }

        var notice = noticeKey is { } key
            ? Clip(Messages.Get(key), width, Color.Yellow)
            : null;
        if (View != ChatView.Conversation)
        {
            var navigation = ActionBar(Messages.Get(View == ChatView.History ? LocalizationKeys.HistoryControls : LocalizationKeys.ChatBackControls), width);
            return notice is not null && height >= 6 ? new Rows(notice, navigation) : navigation;
        }

        var archived = session.Detail.Session.Status == SessionStatus.Archived;
        var composerWidth = Math.Max(1, width - (IsCompact(width, height) ? 0 : PanelInsets));
        var composer = archived ? Clip(Messages.Get(LocalizationKeys.SessionReadOnly), composerWidth, Muted) : DraftLine(composerWidth);
        if (height < 7)
        {
            return notice is not null && height >= 3 ? new Rows(notice, composer) : composer;
        }

        var controls = Messages.Get(LocalizationKeys.ChatControls);
        var actions = ActionBar(Cells(controls) + 2 <= width ? controls : Messages.Get(LocalizationKeys.ChatCompactControls), width);
        var card = Card(Messages.Get(LocalizationKeys.EnterPrompt), composer, width, height, focused: true);
        return notice is not null ? new Rows(notice, card, actions) : new Rows(card, actions);
    }

    private IRenderable DraftLine(int width)
    {
        const string prompt = "> ";
        var marker = terminal.Profile.Capabilities.Unicode ? "▏" : "|";
        var available = width - Cells(prompt) - Cells(marker);
        if (available < 0)
        {
            return Clip($">{marker}", width, Color.Aqua);
        }

        if (draft.Length == 0)
        {
            var hint = Markup.Escape(Ellipsize(Messages.Get(LocalizationKeys.ChatDraftHint), available));
            return new Markup($"[aqua]{prompt}{marker}[/][grey]{hint}[/]");
        }

        var left = draft[..caret];
        var leading = left;
        if (Cells(left) > available)
        {
            var start = left.Length;
            var remaining = available - 1;
            foreach (var offset in StringInfo.ParseCombiningCharacters(left).Reverse())
            {
                remaining -= Cells(left[offset..start]);
                if (remaining < 0)
                {
                    break;
                }

                start = offset;
            }

            leading = available == 0 ? string.Empty : $"…{left[start..]}";
        }

        var trailing = Ellipsize(draft[caret..], available - Cells(leading));
        return new Markup($"[aqua]{prompt}[/]{Markup.Escape(leading)}[aqua]{marker}[/]{Markup.Escape(trailing)}");
    }

    private void RenderCompletedTurns(int width, RenderOptions options)
    {
        var anchorTurn = -1;
        var anchorOffset = 0;
        if (width != transcriptWidth)
        {
            if (firstLine is { } currentLine && turnStarts.Count > 0)
            {
                anchorTurn = Math.Max(0, turnStarts.FindLastIndex(start => start <= currentLine));
                anchorOffset = Math.Max(0, currentLine - turnStarts[anchorTurn]);
            }

            transcript.Clear();
            turnStarts.Clear();
            transcriptWidth = width;
            renderedTurns = 0;
        }

        var completed = pending is null ? turns.Count : turns.Count - 1;
        for (; renderedTurns < completed; renderedTurns++)
        {
            if (renderedTurns > 0)
            {
                transcript.Add([]);
            }

            turnStarts.Add(transcript.Count);
            transcript.AddRange(RenderLines(Turn(turns[renderedTurns], width), options, width));
        }

        if (anchorTurn >= 0)
        {
            var start = turnStarts[anchorTurn];
            var end = anchorTurn + 1 < turnStarts.Count ? turnStarts[anchorTurn + 1] : transcript.Count;
            firstLine = start + Math.Min(anchorOffset, Math.Max(0, end - start - 1));
        }

        if (prependAnchor is { } requestId)
        {
            var index = turns.FindIndex(turn => turn.RequestId == requestId);
            if (index >= 0 && index < turnStarts.Count)
            {
                firstLine = turnStarts[index] + prependOffset;
            }

            prependAnchor = null;
        }
    }

    private int DraftBoundaryAtOrAfter(int position) =>
        StringInfo.ParseCombiningCharacters(draft).FirstOrDefault(boundary => boundary >= position, draft.Length);

    private IRenderable Turn(ChatTurn turn, int width, bool showProgress = true)
    {
        var user = $"{Messages.Get(LocalizationKeys.ChatYou)} · {turn.SentAt:HH:mm:ss}";
        var question = turn.Prompt is { } prompt ? Bubble(user, prompt, UserBorder, width, user: true) : Text.Empty;
        if (turn == pending)
        {
            return showProgress
                ? new Rows(question, Card("AI", Clip(Progress(turn), Math.Max(1, width - PanelInsets), Color.Aqua), width, CompactHeight))
                : question;
        }

        if (turn.Stored && turn.Response is null)
        {
            return question;
        }

        var (message, color, status) = Outcome(turn);
        var answerAt = turn.FinishedAt ?? turn.SentAt.Add(turn.Timer.Elapsed);
        var heading = $"AI · {answerAt:HH:mm:ss}";
        var answer = Bubble(heading, message, color, width);
        var rows = new List<IRenderable>();
        if (turn.Prompt is not null)
        {
            rows.Add(question);
        }

        rows.Add(answer);
        if (turn.Response?.ErrorCode is { } code)
        {
            rows.Add(Plain(Messages.Get(LocalizationKeys.ChatErrorCode, code), color));
            if (turn.Response.CorrelationId is { } correlationId)
            {
                rows.Add(Plain(Messages.Get(LocalizationKeys.ChatCorrelationId, correlationId), Muted));
            }
        }

        var elapsed = turn.Stored ? status : $"{Elapsed(turn)}  ·  {status}";
        rows.Add(Clip($"{elapsed}  ·  F3", width, color));
        return new Rows(rows);
    }

    private string Progress(ChatTurn turn)
    {
        var spinner = terminal.Profile.Capabilities.Unicode ? Spinner.Known.Dots : Spinner.Known.Line;
        var frame = (int)(turn.Timer.Elapsed.TotalMilliseconds / spinner.Interval.TotalMilliseconds % spinner.Frames.Count);
        var key = turn.Status == ChatDisplayStatus.Cancelling ? LocalizationKeys.ChatCancelling : LocalizationKeys.ChatWaiting;
        return $"{spinner.Frames[frame]} {Messages.Get(key)}  ·  {Elapsed(turn)}";
    }

    private static (string Message, Color Color, string Status) Outcome(ChatTurn turn)
    {
        if (turn.Response is { } response)
        {
            if (response.ErrorCode is not { } code)
            {
                return string.IsNullOrWhiteSpace(response.Text)
                    ? (Messages.Get(LocalizationKeys.ChatEmptyAnswer), Color.Yellow, Messages.Get(LocalizationKeys.ChatWarning))
                    : (Clean(response.Text), AnswerBorder, Messages.Get(LocalizationKeys.ChatReceived));
            }

            var key = code switch
            {
                ChatErrorCode.InvalidPrompt => LocalizationKeys.EmptyPrompt,
                ChatErrorCode.InvalidModule => LocalizationKeys.ChatModuleUnavailable,
                ChatErrorCode.ProviderTimeout => LocalizationKeys.RequestTimeout,
                ChatErrorCode.InvalidApiKey => LocalizationKeys.ChatInvalidApiKey,
                ChatErrorCode.AuthenticationRequired => LocalizationKeys.ChatAuthenticationRequired,
                ChatErrorCode.PermissionDenied => LocalizationKeys.ChatPermissionDenied,
                ChatErrorCode.ModelNotFound => LocalizationKeys.ChatModelNotFound,
                ChatErrorCode.InsufficientQuota => LocalizationKeys.ChatInsufficientQuota,
                ChatErrorCode.RateLimit => LocalizationKeys.ChatRateLimit,
                ChatErrorCode.ProviderUnavailable => LocalizationKeys.ChatProviderUnavailable,
                ChatErrorCode.InvalidProviderResponse => LocalizationKeys.ChatInvalidProviderResponse,
                ChatErrorCode.NetworkError => LocalizationKeys.ChatNetworkError,
                ChatErrorCode.Refusal => LocalizationKeys.ChatRefusal,
                ChatErrorCode.SessionBudgetExceeded => LocalizationKeys.ChatBudgetReached,
                ChatErrorCode.ContextLimitExceeded => LocalizationKeys.ChatContextExceeded,
                ChatErrorCode.SessionModelUnavailable => LocalizationKeys.ChatSessionModelUnavailable,
                ChatErrorCode.SessionTurnPending => LocalizationKeys.SessionRecoveryPending,
                ChatErrorCode.SessionTurnInterrupted => LocalizationKeys.SessionInterrupted,
                _ => LocalizationKeys.ChatBackendError
            };
            var warning = code is ChatErrorCode.InvalidPrompt or ChatErrorCode.InvalidModule;
            return (Messages.Get(key), warning ? Color.Yellow : Color.Red,
                Messages.Get(warning ? LocalizationKeys.ChatWarning : LocalizationKeys.RequestFailed));
        }

        return turn.Status switch
        {
            ChatDisplayStatus.Cancelled => (Messages.Get(LocalizationKeys.ChatCancelled), Color.Yellow,
                Messages.Get(LocalizationKeys.ChatCancelled)),
            ChatDisplayStatus.ConnectionTimedOut => (Messages.Get(LocalizationKeys.ChatConnectionTimedOut), Color.Red,
                Messages.Get(LocalizationKeys.RequestFailed)),
            _ => (Messages.Get(LocalizationKeys.ChatConnectionFailed), Color.Red, Messages.Get(LocalizationKeys.RequestFailed))
        };
    }

    private IRenderable Subpage()
    {
        if (View == ChatView.Help)
        {
            return Plain(Messages.Get(LocalizationKeys.ChatHelpText), Muted);
        }

        if (View == ChatView.Summary)
        {
            return new Rows(ChatMetrics.Usage(Messages.Get(LocalizationKeys.ChatUsageSession), session.SessionUsage, branch: false)
                .Concat(["", .. ChatMetrics.Usage(Messages.Get(LocalizationKeys.ChatUsageHistory), session.HistoryUsage, branch: true)])
                .Select(line => Plain(line, Muted)));
        }

        var latest = session.LatestTurn;
        var route = latest?.Receipt.Route ?? session.History.LastRoute;
        var unknown = Messages.Get(LocalizationKeys.ChatUnknown);
        var lines = new List<IRenderable>
        {
            Plain($"{ChatMetrics.DescribeHistory(session.History)} · {session.History.HistoryId:D}", Color.Aqua),
            Plain(Clean(Messages.Get(LocalizationKeys.ActiveModule, route?.ModuleId ?? unknown), singleLine: true), Muted),
            Plain(Clean(Messages.Get(LocalizationKeys.Provider, route?.Provider ?? unknown), singleLine: true), Muted),
            Plain(Clean(Messages.Get(LocalizationKeys.Model, route?.ModelId ?? unknown), singleLine: true), Muted)
        };
        var advertised = module.RuntimeRevision;
        if (route is not null && (advertised is null || route.ModuleId != advertised.ModuleId || route.ConnectionId != advertised.ConnectionId
            || route.Provider != advertised.Provider || route.ModelId != advertised.ModelId))
        {
            advertised = null;
        }
        lines.AddRange(ChatMetrics.Context(latest, advertised).Select(line => Plain(line, Muted)));
        if (latest?.Response?.ErrorCode is { } code)
        {
            lines.Add(Plain(Messages.Get(LocalizationKeys.ChatErrorCode, code), Color.Yellow));
        }

        if (latest?.Response?.CorrelationId is { } correlationId)
        {
            lines.Add(Plain(Messages.Get(LocalizationKeys.ChatCorrelationId, correlationId), Muted));
        }

        return new Rows(lines);
    }

    private static IRenderable Card(string title, IRenderable content, int width, int height, bool focused = false)
    {
        if (IsCompact(width, height))
        {
            return new Rows(ActionBar(title, width), content);
        }

        return new Panel(content)
        {
            Header = new PanelHeader($"[bold aqua]{Markup.Escape(title)}[/]"),
            Border = BoxBorder.Rounded,
            BorderStyle = new Style(focused ? Color.Aqua : CardBorder),
            Padding = new Padding(1, 0, 1, 0),
            Expand = true
        };
    }

    private static IRenderable Bubble(string title, string body, Color border, int width, bool user = false)
    {
        if (width < MinimumBubbleWidth)
        {
            return new Rows(Clip(title, width, border), Plain(body, Color.Default));
        }

        var lines = body.Split('\n');
        var narrow = width < NarrowWidth;
        var padding = narrow ? 0 : 1;
        var maximum = narrow ? width : width * (user ? 3 : 4) / 5;
        var bubbleWidth = Math.Min(maximum, Math.Max(Cells(title) + 6, lines.Max(Cells) + 2 * padding + 2));
        var contentWidth = bubbleWidth - 2 * padding - 2;
        var panel = new Panel(new Rows(lines.Select(line => MessageLine(line, contentWidth))))
        {
            Header = new PanelHeader($"[bold]{Markup.Escape(title)}[/]"),
            Border = BoxBorder.Rounded,
            BorderStyle = new Style(border),
            Padding = new Padding(padding, 0, padding, 0),
            Width = bubbleWidth
        };
        return user ? Align.Right(panel) : Align.Left(panel);
    }

    private static IRenderable MessageLine(string line, int width)
    {
        var prefix = ListPrefix.Match(line);
        if (!prefix.Success || prefix.Length >= width)
        {
            return Plain(line, Color.Default);
        }

        return new Grid()
            .AddColumn(new GridColumn { Width = prefix.Length, Padding = new Padding(0, 0, 0, 0) })
            .AddColumn(new GridColumn { Padding = new Padding(0, 0, 0, 0) })
            .AddRow(new Text(prefix.Value), Plain(line[prefix.Length..], Color.Default));
    }

    private static Text ActionBar(string label, int width)
    {
        var text = width > 2 ? $" {Ellipsize(label, width - 2)} " : Ellipsize(label, width);
        var padding = Math.Max(0, width - Cells(text));
        return new Text(text + new string(' ', padding), new Style(Color.White, ActionBackground));
    }

    private static Text Plain(string text, Color color) => new(text, new Style(color)) { Overflow = Overflow.Fold };

    private static Text Clip(string text, int width, Color color) => new(Ellipsize(text, width), new Style(color));

    private static string Ellipsize(string text, int width)
    {
        if (width <= 0)
        {
            return string.Empty;
        }

        var segment = new Segment(text, Style.Plain);
        return segment.CellCount() <= width ? text : $"{Segment.Truncate(segment, width - 1)?.Text}…";
    }

    private static string Elapsed(ChatTurn turn) => Messages.Get(LocalizationKeys.ChatElapsed, turn.Timer.Elapsed.TotalSeconds);

    private static bool IsCompact(int width, int height) => width < 42 || height < CompactHeight;

    private static int Cells(string text) => Segment.CellCount([new Segment(text, Style.Plain)]);

    private static Segment[][] RenderLines(IRenderable content, RenderOptions options, int width) =>
        Segment.SplitLines(content.Render(options, width)).Select(line => line.ToArray()).ToArray();

    private sealed class ChatTurn(string? prompt, DateTimeOffset sentAt, bool stored = false)
    {
        public string? Prompt { get; } = prompt;
        public DateTimeOffset SentAt { get; } = sentAt;
        public Stopwatch Timer { get; } = stored ? new Stopwatch() : Stopwatch.StartNew();
        public bool Stored { get; } = stored;
        public Guid? RequestId { get; init; }
        public DateTimeOffset? FinishedAt { get; init; }
        public ChatDisplayStatus Status { get; set; }
        public ChatResponseDto? Response { get; set; }
    }

    private sealed class ScreenRows(IReadOnlyList<Segment[]> rows) : IRenderable
    {
        public Measurement Measure(RenderOptions options, int maxWidth)
        {
            var width = Math.Min(maxWidth, rows.Select(Segment.CellCount).DefaultIfEmpty().Max());
            return new Measurement(width, width);
        }

        public IEnumerable<Segment> Render(RenderOptions options, int maxWidth)
        {
            for (var index = 0; index < rows.Count; index++)
            {
                if (index > 0)
                {
                    yield return Segment.LineBreak;
                }

                var remaining = maxWidth;
                foreach (var segment in rows[index])
                {
                    if (remaining <= 0)
                    {
                        break;
                    }

                    var cells = segment.CellCount();
                    if (cells > remaining)
                    {
                        if (Segment.Truncate(segment, remaining) is { } clipped)
                        {
                            yield return clipped;
                        }

                        break;
                    }

                    yield return segment;
                    remaining -= cells;
                }
            }
        }
    }
}

internal enum ChatView
{
    Conversation,
    Help,
    Summary,
    Details,
    History
}

internal enum ChatDisplayStatus
{
    Waiting,
    Cancelling,
    Received,
    Cancelled,
    ConnectionFailed,
    ConnectionTimedOut
}
