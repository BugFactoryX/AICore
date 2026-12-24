namespace AICore.Tests.ConsoleClient;

[TestClass]
public sealed class ConsoleSessionTests(TestContext context)
{
    private const string ModuleId = "test";
    private const string FirstPrompt = "Fekete, meleg férfikabátot keresek.";
    private const string BranchPrompt = "XL méretet, vízlepergető anyagból.";
    private static readonly ActiveModuleDto Module = new(ModuleId, "Synthetic", "test-model");

    [TestMethod]
    public async Task ReopensAndContinuesSavedConversationAfterBothApplicationsRestart()
    {
        var cancellationToken = context.CancellationToken;
        await using var fixture = new LocalSessionApiFixture();
        await fixture.StartAsync(cancellationToken);
        Guid sessionId;
        Guid originalRequest;
        using (var terminal = new ConsoleTestTerminal())
        using (var settings = fixture.CreateSettings("en"))
        {
            await using var services = ConsoleRegistration.BuildServiceProvider(settings, terminal);
            var api = services.GetRequiredService<SessionApiClient>();
            var session = services.GetRequiredService<ChatSession>();
            await session.CreateAsync(cancellationToken);
            sessionId = session.Detail.Session.SessionId;
            originalRequest = (await SendAsync(services, session, "Saved before restart", cancellationToken)).Turn!.RequestId;
            var renamed = await api.UpdateAsync(session.Detail.Session, "Saved conversation", null, cancellationToken);
            var archived = await api.UpdateAsync(renamed.Session, null, SessionStatus.Archived, cancellationToken);
            Assert.AreEqual(SessionStatus.Archived, archived.Session.Status);
            Assert.IsTrue(archived.Session.UpdatedAtUtc >= renamed.Session.UpdatedAtUtc);
            var reopened = await api.UpdateAsync(archived.Session, null, SessionStatus.Active, cancellationToken);
            Assert.AreEqual(SessionStatus.Active, reopened.Session.Status);
        }

        await fixture.StopAsync();
        var provider = new SyntheticChat.Provider();
        await fixture.StartAsync(cancellationToken, provider);
        using var restartedTerminal = new ConsoleTestTerminal();
        using var restartedSettings = fixture.CreateSettings("en");
        await using var restarted = ConsoleRegistration.BuildServiceProvider(restartedSettings, restartedTerminal);
        var restartedApi = restarted.GetRequiredService<SessionApiClient>();
        var saved = (await restartedApi.ListAsync(null, cancellationToken)).Items.Single();
        Assert.AreEqual(sessionId, saved.SessionId);
        Assert.AreEqual("Saved conversation", saved.Title);
        var resumed = restarted.GetRequiredService<ChatSession>();
        await resumed.OpenAsync(await restartedApi.GetAsync(saved.SessionId, cancellationToken), cancellationToken);
        CollectionAssert.AreEqual(new[] { "Saved before restart", "Reply Saved before restart" }, resumed.Entries.Select(item => item.Content).ToArray());
        Assert.AreEqual(originalRequest, resumed.LatestTurn?.Receipt.RequestId);

        var continued = await SendAsync(restarted, resumed, "After restart", cancellationToken);
        Assert.AreEqual(saved.SessionId, continued.Turn?.SessionId);
        Assert.AreEqual(resumed.History.HistoryId, continued.Turn?.HistoryId);
        Assert.AreNotEqual(originalRequest, continued.Turn?.RequestId);
        Assert.HasCount(1, provider.Requests);
        Assert.HasCount(4, resumed.Entries);
    }

    [TestMethod]
    public async Task PagesThroughCompleteTranscriptBeyondTheModelContext()
    {
        var token = context.CancellationToken;
        await using var fixture = new LocalSessionApiFixture();
        await fixture.StartAsync(token);
        using var terminal = new ConsoleTestTerminal();
        using var settings = fixture.CreateSettings("en");
        await using var services = ConsoleRegistration.BuildServiceProvider(settings, terminal);
        var api = services.GetRequiredService<SessionApiClient>();
        var detail = await api.CreateAsync(token);
        var sessionId = detail.Session.SessionId;
        var route = new ModelRouteDto(ModuleId, ModuleId, Module.Provider, Module.ModelId);
        const int turnCount = 32;
        for (var index = 0; index < turnCount; index++)
        {
            var turn = fixture.Sessions.BeginTurn(new ChatTurnStart(sessionId, detail.MainHistoryId, Guid.NewGuid(), route,
                $"Original prompt {index} {new string('x', 140)}"), token);
            var completed = fixture.Sessions.FinishTurn(new ChatTurnFinish(sessionId, turn.Receipt.RequestId, ChatTurnStatus.Completed,
                new ChatResponseDto($"Original answer {index}")), token);
            Assert.AreEqual(ChatTurnStatus.Completed, completed.Receipt.Status);
        }

        var session = services.GetRequiredService<ChatSession>();
        await session.OpenAsync(await api.GetAsync(sessionId, token), token);
        Assert.HasCount(25, session.Entries);
        Assert.IsNotNull(session.OlderCursor);
        while (session.OlderCursor.HasValue)
        {
            var before = session.Entries.Length;
            await session.LoadOlderAsync(token);
            Assert.IsGreaterThan(before, session.Entries.Length);
        }

        Assert.HasCount(turnCount * 2, session.Entries);
        Assert.HasCount(turnCount * 2, session.Entries.Select(item => item.EntryId).Distinct());
        Assert.IsTrue(session.Entries.Select(item => item.Sequence).SequenceEqual(session.Entries.Select(item => item.Sequence).Order()));
        StringAssert.StartsWith(session.Entries[0].Content, "Original prompt 0 ");
        Assert.AreEqual("Original answer 31", session.Entries[^1].Content);
        Assert.AreEqual(route, session.History.LastRoute);

        terminal.Press(ConsoleKey.F4);
        for (var index = 0; index < turnCount; index++)
        {
            terminal.Press(ConsoleKey.PageUp);
        }

        terminal.Press(ConsoleKey.F10);
        await services.GetRequiredService<ChatPage>().RunAsync(Module, session.Detail, token);
        StringAssert.Contains(terminal.Output, "Original prompt 0 ");
    }

    [TestMethod]
    public async Task F4ShowsSubHistoryAndF5KeepsTheOriginalConversation()
    {
        var token = context.CancellationToken;
        var priorCulture = CultureInfo.CurrentCulture;
        var priorUiCulture = CultureInfo.CurrentUICulture;
        var hungarian = CultureInfo.GetCultureInfo("hu-HU");
        CultureInfo.CurrentCulture = hungarian;
        CultureInfo.CurrentUICulture = hungarian;
        try
        {
            await VerifyHistoryViewsAsync(token);
        }
        finally
        {
            CultureInfo.CurrentCulture = priorCulture;
            CultureInfo.CurrentUICulture = priorUiCulture;
        }
    }

    [TestMethod]
    public async Task EscapeRecoversTheOriginalIdAndOnlyAnExplicitNewMessageReconnects()
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(context.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));
        var token = timeout.Token;
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var provider = new SyntheticChat.Provider(async (request, cancellationToken) =>
        {
            if (request.UserPrompt == "Hold for Escape")
            {
                started.SetResult();
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            }

            return SyntheticChat.Reply(request);
        });
        await using var fixture = new LocalSessionApiFixture();
        await fixture.StartAsync(token, provider);
        using var terminal = new ConsoleTestTerminal();
        using var settings = fixture.CreateSettings("en");
        await using var services = ConsoleRegistration.BuildServiceProvider(settings, terminal);
        var api = services.GetRequiredService<SessionApiClient>();
        var detail = await api.CreateAsync(token);
        var sessionId = detail.Session.SessionId;
        terminal.Type("Hold for Escape");
        terminal.Press(ConsoleKey.Enter);
        var page = services.GetRequiredService<ChatPage>().RunAsync(Module, detail, token);
        try
        {
            await started.Task.WaitAsync(token);
            var pending = (await api.GetEntriesAsync(sessionId, detail.MainHistoryId, null, token)).Items.Single();
            var restartedSession = services.GetRequiredService<ChatSession>();
            await restartedSession.OpenAsync(await api.GetAsync(sessionId, token), token);
            Assert.AreEqual(pending.RequestId, restartedSession.PendingRequestId);
            Assert.AreEqual(ChatRecovery.Pending, await restartedSession.RecoverAsync(token));
            Assert.AreEqual(1L, restartedSession.SessionUsage?.ReservedCallCount);
            Assert.IsGreaterThan(0L, restartedSession.SessionUsage?.ReservedTokens.GetValueOrDefault() ?? 0L);

            terminal.Press(ConsoleKey.Escape);
            ChatTurnDetailDto? cancelled;
            do
            {
                await Task.Delay(40, token);
                cancelled = await api.FindTurnAsync(sessionId, pending.RequestId, token);
            }
            while (cancelled?.Receipt.Status == ChatTurnStatus.Pending);

            Assert.IsNotNull(cancelled);
            Assert.AreEqual(ChatTurnStatus.Cancelled, cancelled.Receipt.Status);
            Assert.AreEqual(ChatRecovery.Restored, await restartedSession.RecoverAsync(token));
            Assert.AreEqual(pending.RequestId, restartedSession.LatestTurn?.Receipt.RequestId);
            Assert.AreEqual(1L, restartedSession.SessionUsage?.UncertainCallCount);
            Assert.HasCount(1, provider.Requests);

            var recoveredLabel = Messages.Get(LocalizationKeys.SessionRecovered);
            var pendingLabel = Messages.Get(LocalizationKeys.SessionRecoveryPending);
            while (!terminal.Output.Contains(recoveredLabel, StringComparison.Ordinal)
                && !terminal.Output.Contains(pendingLabel, StringComparison.Ordinal))
            {
                await Task.Delay(40, token);
            }

            terminal.Type("Explicit follow-up");
            terminal.Press(ConsoleKey.Enter);
            while (!terminal.Output.Contains("Reply Explicit follow-up", StringComparison.Ordinal))
            {
                await Task.Delay(40, token);
            }

            terminal.Press(ConsoleKey.F10);
            await page;
            var entries = (await api.GetEntriesAsync(sessionId, detail.MainHistoryId, null, token)).Items;
            Assert.HasCount(2, entries.Select(item => item.RequestId).Distinct());
            CollectionAssert.AreEqual(new[] { "Hold for Escape", "Explicit follow-up" }, provider.Requests.Select(request => request.UserPrompt).ToArray());
        }
        finally
        {
            if (!page.IsCompleted)
            {
                await timeout.CancelAsync();
                try
                {
                    await page;
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                }
            }
        }
    }

    [TestMethod]
    public async Task ReportsMeasuredUsageAndEnforcesTheBackendBudget()
    {
        var token = context.CancellationToken;
        var provider = new SyntheticChat.Provider();
        await using var fixture = new LocalSessionApiFixture();
        await fixture.StartAsync(token, provider, new SessionBudgetOptions { MaxTokens = 100, CostLimitMicros = 10_000, Currency = "USD" });
        using var terminal = new ConsoleTestTerminal();
        using var settings = fixture.CreateSettings("en");
        await using var services = ConsoleRegistration.BuildServiceProvider(settings, terminal);
        var session = services.GetRequiredService<ChatSession>();
        await session.CreateAsync(token);
        await SendAsync(services, session, "First question", token);
        var usage = session.SessionUsage;
        Assert.IsNotNull(usage);
        Assert.AreEqual(50L, usage.ReportedTokens?.Input);
        Assert.AreEqual(10L, usage.ReportedTokens?.Output);
        Assert.AreEqual(40L, usage.RemainingTokens);
        Assert.AreEqual(new SessionMoneyDto("USD", 9_940), usage.RemainingCost);
        Assert.AreEqual(0L, usage.ReservedTokens);
        Assert.AreEqual(50L, session.LatestTurn?.ReportedInputTokens);
        Assert.AreEqual(2048, session.LatestTurn?.Response?.RuntimeRevision?.ContextWindowTokens);
        var displayed = string.Join('\n', ChatMetrics.Usage("Usage", usage, branch: false));
        StringAssert.Contains(displayed, Messages.Get(LocalizationKeys.ChatUnknown));
        StringAssert.Contains(displayed, "USD");

        var rejected = await SendAsync(services, session, new string('q', 400), token);
        Assert.AreEqual(ChatErrorCode.SessionBudgetExceeded, rejected.ErrorCode);
        Assert.HasCount(1, provider.Requests);
        var screen = new ChatScreen(terminal, Module, session);
        screen.LoadTranscript();
        terminal.Write(screen.Render(HubConnectionState.Connected, screen.Size.Width, screen.Size.Height));
        StringAssert.Contains(terminal.Output, Messages.Get(LocalizationKeys.ChatBudgetReached));
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task MenuDeletesOnlyAfterExplicitConfirmation(bool confirm)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(context.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        var token = timeout.Token;
        await using var fixture = new LocalSessionApiFixture();
        await fixture.StartAsync(token);
        using var terminal = new ConsoleTestTerminal();
        using var settings = fixture.CreateSettings("en");
        await using var services = ConsoleRegistration.BuildServiceProvider(settings, terminal);
        var api = services.GetRequiredService<SessionApiClient>();
        var session = await api.CreateAsync(token);

        terminal.Press(ConsoleKey.DownArrow);
        terminal.Press(ConsoleKey.Enter);
        terminal.Press(ConsoleKey.Enter);
        terminal.Press(ConsoleKey.DownArrow);
        terminal.Press(ConsoleKey.DownArrow);
        terminal.Press(ConsoleKey.DownArrow);
        terminal.Press(ConsoleKey.Enter);
        if (confirm)
        {
            terminal.Type("y");
        }

        terminal.Press(ConsoleKey.Enter);
        if (!confirm)
        {
            for (var index = 0; index < 4; index++)
            {
                terminal.Press(ConsoleKey.DownArrow);
            }

            terminal.Press(ConsoleKey.Enter);
            terminal.Press(ConsoleKey.DownArrow);
            terminal.Press(ConsoleKey.Enter);
        }

        terminal.Press(ConsoleKey.DownArrow);
        terminal.Press(ConsoleKey.DownArrow);
        terminal.Press(ConsoleKey.Enter);
        await services.GetRequiredService<MainMenu>().RunAsync(token);
        StringAssert.Contains(terminal.Output, Messages.Get(LocalizationKeys.SessionDeleteConfirm, session.Session.Title));
        Assert.HasCount(confirm ? 0 : 1, (await api.ListAsync(null, token)).Items);
    }

    [TestMethod]
    public async Task InteractiveConsoleCannotReadBenchmarkEvenIfKeyFilesContainTheSameValue()
    {
        var token = context.CancellationToken;
        var provider = new SyntheticChat.Provider();
        await using var fixture = new LocalSessionApiFixture();
        fixture.ReuseInteractiveKeyForBenchmark();
        await fixture.StartAsync(token, provider, scope: SessionDataScope.Benchmark);
        using var terminal = new ConsoleTestTerminal();
        using var settings = fixture.CreateSettings("en");
        await using var services = ConsoleRegistration.BuildServiceProvider(settings, terminal);
        var api = services.GetRequiredService<SessionApiClient>();
        var error = await Assert.ThrowsAsync<HttpRequestException>(async () => await api.ListAsync(null, token));
        Assert.AreEqual(HttpStatusCode.Unauthorized, error.StatusCode);
        var response = await services.GetRequiredService<ChatHubClient>().ChatAsync(new ChatRequestDto("Denied")
        {
            ModuleId = ModuleId,
            SessionId = Guid.NewGuid(),
            RequestId = Guid.NewGuid()
        }, token);
        Assert.AreEqual(ChatErrorCode.AuthenticationRequired, response.ErrorCode);
        Assert.IsEmpty(provider.Requests);
    }

    [TestMethod]
    [DataRow("hu-HU", "ismeretlen", "Becsült költség")]
    [DataRow("en-US", "unknown", "Estimated cost")]
    [DataRow("ru-RU", "неизвестно", "Расчётная стоимость")]
    public async Task RendersLocalizedUnknownUsageAfterResizingAndEditsUnicodeGraphemes(string locale, string unknown, string costLabel)
    {
        var priorCulture = CultureInfo.CurrentCulture;
        var priorUiCulture = CultureInfo.CurrentUICulture;
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(locale);
        CultureInfo.CurrentUICulture = CultureInfo.CurrentCulture;
        try
        {
            var token = context.CancellationToken;
            await using var fixture = new LocalSessionApiFixture();
            var provider = new SyntheticChat.Provider((_, _) => Task.FromResult(new LlmResponseDto("Synthetic reply")));
            await fixture.StartAsync(token, provider);
            using var terminal = new ConsoleTestTerminal();
            using var settings = fixture.CreateSettings(locale);
            await using var services = ConsoleRegistration.BuildServiceProvider(settings, terminal);
            var session = services.GetRequiredService<ChatSession>();
            await session.CreateAsync(token);
            await SendAsync(services, session, "Usage omitted", token);
            Assert.IsNull(session.SessionUsage?.ReportedTokens?.Input);
            Assert.IsNull(session.LatestTurn?.ReportedInputTokens);
            Assert.AreEqual(1L, session.SessionUsage?.UnreportedCallCount);

            var screen = new ChatScreen(terminal, Module, session);
            screen.LoadTranscript();
            screen.Show(ChatView.Summary);
            terminal.Write(screen.Render(HubConnectionState.Connected, screen.Size.Width, screen.Size.Height));
            StringAssert.Contains(terminal.Output, costLabel);
            StringAssert.Contains(terminal.Output, unknown);
            screen.Show(ChatView.Conversation);
            terminal.Type("árvíz🙂е\u0301");
            while (terminal.ReadKey(intercept: true) is { } key)
            {
                var accepted = screen.EditDraft(key);
                Assert.AreEqual(!char.IsHighSurrogate(key.KeyChar), accepted);
            }

            terminal.Profile.Width = 42;
            terminal.Profile.Height = 12;
            terminal.Write(screen.Render(HubConnectionState.Connected, screen.Size.Width, screen.Size.Height));
            Assert.AreEqual((42, 12), screen.Size);
            Assert.IsTrue(screen.EditDraft(new ConsoleKeyInfo('\b', ConsoleKey.Backspace, false, false, false)));
            Assert.AreEqual("árvíz🙂", screen.TakeDraft());
            terminal.Profile.Width = 112;
            terminal.Profile.Height = 32;
            terminal.Write(screen.Render(HubConnectionState.Connected, screen.Size.Width, screen.Size.Height));
            Assert.AreEqual((112, 32), screen.Size);
        }
        finally
        {
            CultureInfo.CurrentCulture = priorCulture;
            CultureInfo.CurrentUICulture = priorUiCulture;
        }
    }

    private async Task VerifyHistoryViewsAsync(CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));
        var token = timeout.Token;
        var synthetic = new SyntheticChat.Provider((request, _) => Task.FromResult(SyntheticChat.Reply(request) with
        {
            Text = request.UserPrompt == FirstPrompt
                ? "A bélelt télikabát jó kiindulás. Milyen méretet keresel?"
                : "XL méret és vízlepergető anyag. A szabást és a bélést is érdemes ellenőrizni.",
            Usage = new ModelTokensDto(140, 38, 178, 24, 6)
        }));
        await using var fixture = new LocalSessionApiFixture();
        await fixture.StartAsync(token, synthetic, new SessionBudgetOptions
        {
            MaxTokens = 12_000,
            CostLimitMicros = 2_000_000,
            BranchMaxTokens = 4_000,
            BranchCostLimitMicros = 1_000_000,
            Currency = "USD"
        });
        using var terminal = new ConsoleTestTerminal();
        using var settings = fixture.CreateSettings("hu-HU");
        await using var services = ConsoleRegistration.BuildServiceProvider(settings, terminal);
        var api = services.GetRequiredService<SessionApiClient>();
        var state = services.GetRequiredService<ChatSession>();
        var created = await api.CreateAsync(token);
        var named = await api.UpdateAsync(created.Session, "Téli ruhatár", null, token);
        await state.OpenAsync(named, token);
        await SendAsync(services, state, FirstPrompt, token);
        var branchRequest = state.PrepareRequest(BranchPrompt, ModuleId) with { Branch = new(HistoryPurpose.Task, "Télikabát") };
        var hub = services.GetRequiredService<ChatHubClient>();
        var branchResult = await hub.ChatAsync(branchRequest, token);
        Assert.IsNull(branchResult.ErrorCode);
        Assert.AreEqual(ChatRecovery.Restored, await state.RecoverAsync(token));
        Assert.AreNotEqual(state.Detail.MainHistoryId, state.History.HistoryId);
        Assert.AreEqual("Télikabát", state.History.ScopeKey);
        Assert.AreEqual(140L, state.HistoryUsage?.ReportedTokens?.Input);
        Assert.AreEqual(280L, state.SessionUsage?.ReportedTokens?.Input);
        Assert.AreEqual(Module.ModelId, state.History.LastRoute?.ModelId);
        var reopened = services.GetRequiredService<ChatSession>();
        await reopened.OpenAsync(await api.GetAsync(named.Session.SessionId, token), token);
        Assert.AreEqual(state.History.HistoryId, reopened.History.HistoryId);
        CaptureViews(state, hub.State);

        terminal.Press(ConsoleKey.F4);
        terminal.Press(ConsoleKey.UpArrow);
        terminal.Press(ConsoleKey.Enter);
        terminal.Press(ConsoleKey.DownArrow);
        terminal.Press(ConsoleKey.Enter);
        terminal.Press(ConsoleKey.F2);
        terminal.Press(ConsoleKey.F3);
        terminal.Press(ConsoleKey.F5);
        terminal.Press(ConsoleKey.F10);
        await services.GetRequiredService<ChatPage>().RunAsync(Module, state.Detail, token);
        StringAssert.Contains(terminal.Output, FirstPrompt);
        StringAssert.Contains(terminal.Output, BranchPrompt);
        StringAssert.Contains(terminal.Output, Messages.Get(LocalizationKeys.ChatUsageSession));
        StringAssert.Contains(terminal.Output, Messages.Get(LocalizationKeys.ChatDetails));
        StringAssert.Contains(terminal.Output, Messages.Get(LocalizationKeys.SessionCreated));
        var saved = await api.ListAsync(null, token);
        Assert.HasCount(2, saved.Items);
        Assert.AreEqual("Téli ruhatár", (await api.GetAsync(named.Session.SessionId, token)).Session.Title);
        Assert.HasCount(2, synthetic.Requests);
    }

    private static async Task<ChatResponseDto> SendAsync(ServiceProvider services, ChatSession session, string prompt, CancellationToken token)
    {
        var hub = services.GetRequiredService<ChatHubClient>();
        var response = await hub.ChatAsync(session.PrepareRequest(prompt, ModuleId), token);
        Assert.IsNotNull(response.Turn);
        Assert.AreEqual(ChatRecovery.Restored, await session.RecoverAsync(token));
        return response;
    }

    private static void CaptureViews(ChatSession state, HubConnectionState connection)
    {
        var destination = Environment.GetEnvironmentVariable("AICORE_ETAP43_CAPTURE_ROOT");
        if (string.IsNullOrEmpty(destination))
        {
            return;
        }

        foreach (var view in new[] { ChatView.Conversation, ChatView.History, ChatView.Summary, ChatView.Details })
        {
            using var terminal = new ConsoleTestTerminal();
            var screen = new ChatScreen(terminal, Module, state);
            screen.LoadTranscript();
            screen.Show(view);
            terminal.Write(screen.Render(connection, screen.Size.Width, screen.Size.Height));
            File.WriteAllText(Path.Combine(destination, $"ETAP43-{view}.ansi"), terminal.Output);
        }
    }
}
