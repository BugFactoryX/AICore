namespace AICore.Tests.Sessions;

[TestClass]
public sealed class StatefulChatTests(TestContext context)
{
    private CancellationToken CancellationToken => context.CancellationToken;

    [TestMethod]
    public async Task SlidingWindowSendsOnlyRecentCompletePairsAndKeepsOriginalHistory()
    {
        using var data = new PrivateSessionTestData();
        using var services = data.OpenServices(CancellationToken, models: [SyntheticChat.Model()], contextLimit: 180);
        var sessions = services.GetRequiredService<SessionService>();
        var (chat, provider) = SyntheticChat.Build(sessions);
        var session = Create(sessions);

        await Send(chat, session, "user1");
        await Send(chat, session, "user2");
        var last = await Send(chat, session, "user3");

        Assert.IsNull(last.ErrorCode);
        var requests = provider.Requests.ToArray();
        Assert.HasCount(3, requests);
        Assert.IsEmpty(requests[0].History);
        Assert.HasCount(2, requests[1].History);
        CollectionAssert.AreEqual(new LlmMessageDto[]
        {
            new(HistoryEntryRole.User, "user2"),
            new(HistoryEntryRole.Assistant, "Reply user2")
        }, requests[2].History);
        var stored = sessions.GetEntries(session.Session.SessionId, session.MainHistoryId, null, null, CancellationToken);
        CollectionAssert.AreEqual(new[] { "user1", "Reply user1", "user2", "Reply user2", "user3", "Reply user3" },
            stored.Items.Select(entry => entry.Content).ToArray());
        var usage = sessions.GetUsage(session.Session.SessionId, null, CancellationToken);
        Assert.AreEqual(180L, usage.ReportedTokens?.Total);
        Assert.AreEqual(180L, usage.BudgetedTokens);
        Assert.AreEqual(3L, usage.ReportedCallCount);
    }

    [TestMethod]
    public async Task ModuleSwitchAndExplicitBranchesIsolateContext()
    {
        using var data = new PrivateSessionTestData();
        using var services = data.OpenServices(CancellationToken, models: [SyntheticChat.Model(), SyntheticChat.Model("other")]);
        var sessions = services.GetRequiredService<SessionService>();
        var provider = new SyntheticChat.Provider();
        var executor = new LlmCallExecutor(sessions, NullLogger<LlmCallExecutor>.Instance);
        var chat = new PromptOrchestrator([new SyntheticChat.Module(executor, provider), new SyntheticChat.Module(executor, provider, "other")],
            sessions, NullLogger<PromptOrchestrator>.Instance);
        var session = Create(sessions);
        var first = await Send(chat, session, "first", moduleId: "test");
        var switched = await Send(chat, session, "switch", session.MainHistoryId, moduleId: "other");
        var task = await Send(chat, session, "task", session.MainHistoryId, new HistoryBranchDto(HistoryPurpose.Task, "separate"), "test");
        var segment = await Send(chat, session, "segment", session.MainHistoryId, new HistoryBranchDto(HistoryPurpose.ContextSegment), "test");
        Assert.IsNotNull(first.Turn);
        Assert.IsNotNull(switched.Turn);
        Assert.IsNotNull(task.Turn);
        Assert.IsNotNull(segment.Turn);
        var followUp = await Send(chat, session, "follow-up", task.Turn.HistoryId, moduleId: "test");
        Assert.AreEqual(task.Turn.HistoryId, followUp.Turn?.HistoryId);
        var details = sessions.Get(session.Session.SessionId, CancellationToken);
        Assert.AreEqual(HistoryPurpose.Module, details.Histories.Single(history => history.HistoryId == switched.Turn.HistoryId).Purpose);
        Assert.AreEqual(HistoryPurpose.Task, details.Histories.Single(history => history.HistoryId == task.Turn.HistoryId).Purpose);
        Assert.AreEqual(HistoryPurpose.ContextSegment, details.Histories.Single(history => history.HistoryId == segment.Turn.HistoryId).Purpose);
        Assert.AreEqual(session.MainHistoryId, details.Histories.Single(history => history.HistoryId == task.Turn.HistoryId).ParentHistoryId);
        var requests = provider.Requests.ToArray();
        Assert.IsTrue(requests.Take(4).All(request => request.History.Length == 0));
        CollectionAssert.AreEqual(new[] { "task", "Reply task" }, requests[4].History.Select(message => message.Text).ToArray());
    }

    [TestMethod]
    public async Task OversizedTurnIsPreservedButNeverReachesTheProvider()
    {
        using var data = new PrivateSessionTestData();
        using var services = data.OpenServices(CancellationToken, models: [SyntheticChat.Model()], contextLimit: 128);
        var sessions = services.GetRequiredService<SessionService>();
        var (chat, provider) = SyntheticChat.Build(sessions);
        var session = Create(sessions);
        var prompt = new string('é', 100);
        var result = await Send(chat, session, prompt);
        Assert.AreEqual(ChatErrorCode.ContextLimitExceeded, result.ErrorCode);
        Assert.AreEqual(ChatTurnStatus.Rejected, result.Turn?.Status);
        Assert.IsEmpty(provider.Requests);
        Assert.AreEqual(prompt, sessions.GetEntries(session.Session.SessionId, session.MainHistoryId, null, null, CancellationToken).Items.Single().Content);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task BranchBudgetRotatesWithoutResettingTheSessionLimit(bool money)
    {
        using var data = new PrivateSessionTestData();
        var budget = money
            ? new SessionBudgetOptions { CostLimitMicros = 171, BranchCostLimitMicros = 111, Currency = "USD" }
            : new SessionBudgetOptions { MaxTokens = 171, BranchMaxTokens = 111 };
        using var services = data.OpenServices(CancellationToken, budget: budget, models: [SyntheticChat.Model()]);
        var sessions = services.GetRequiredService<SessionService>();
        var (chat, provider) = SyntheticChat.Build(sessions);
        var session = Create(sessions);
        var first = await Send(chat, session, "one");
        var secondId = Guid.NewGuid();
        var second = await Send(chat, session, "two", session.MainHistoryId, requestId: secondId);
        Assert.IsNotNull(first.Turn);
        Assert.IsNotNull(second.Turn);
        Assert.AreEqual(ChatTurnStatus.Completed, first.Turn.Status);
        Assert.AreEqual(ChatTurnStatus.Completed, second.Turn.Status);
        Assert.AreNotEqual(first.Turn.HistoryId, second.Turn.HistoryId);
        Assert.AreEqual(HistoryPurpose.BudgetSegment, sessions.Get(session.Session.SessionId, CancellationToken)
            .Histories.Single(history => history.HistoryId == second.Turn.HistoryId).Purpose);
        Assert.IsEmpty(provider.Requests.Last().History);
        var replay = await Send(chat, session, "two", session.MainHistoryId, requestId: secondId);
        Assert.AreEqual(second, replay);

        var denied = await Send(chat, session, "three", second.Turn.HistoryId);
        Assert.AreEqual(ChatErrorCode.SessionBudgetExceeded, denied.ErrorCode);
        Assert.HasCount(2, provider.Requests);
        var usage = sessions.GetUsage(session.Session.SessionId, null, CancellationToken);
        Assert.AreEqual(120L, usage.BudgetedTokens);
        Assert.AreEqual(new SessionMoneyDto("USD", 120), usage.EstimatedCosts.Single());
        Assert.AreEqual(60L, sessions.GetUsage(session.Session.SessionId, first.Turn.HistoryId, CancellationToken).BudgetedTokens);
        Assert.AreEqual("one", sessions.GetEntries(session.Session.SessionId, first.Turn.HistoryId, null, null, CancellationToken).Items[0].Content);
        Assert.AreEqual("two", sessions.GetEntries(session.Session.SessionId, second.Turn.HistoryId, null, null, CancellationToken).Items[0].Content);
    }

    [TestMethod]
    public async Task ParallelBranchesCannotBothReserveTheLastSessionTokens()
    {
        using var data = new PrivateSessionTestData();
        using var services = data.OpenServices(CancellationToken, budget: new SessionBudgetOptions { MaxTokens = 150 },
            models: [SyntheticChat.Model()]);
        var sessions = services.GetRequiredService<SessionService>();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var provider = new SyntheticChat.Provider(async (request, token) =>
        {
            entered.SetResult();
            await release.Task.WaitAsync(token);
            return SyntheticChat.Reply(request);
        });
        var (chat, _) = SyntheticChat.Build(sessions, provider);
        var session = Create(sessions);
        var first = Send(chat, session, "first", branch: new HistoryBranchDto(HistoryPurpose.Task, "first"));
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10), CancellationToken);
            var duringCall = sessions.GetUsage(session.Session.SessionId, null, CancellationToken);
            Assert.AreEqual(1L, duringCall.ReservedCallCount);
            Assert.IsNull(duringCall.ReportedTokens);
            var second = await Send(chat, session, "second", branch: new HistoryBranchDto(HistoryPurpose.Task, "second"));
            Assert.AreEqual(ChatErrorCode.SessionBudgetExceeded, second.ErrorCode);
            Assert.HasCount(1, provider.Requests);
        }
        finally
        {
            release.SetResult();
        }

        Assert.AreEqual(ChatTurnStatus.Completed, (await first).Turn?.Status);
        Assert.AreEqual(60L, sessions.GetUsage(session.Session.SessionId, null, CancellationToken).BudgetedTokens);
    }

    [TestMethod]
    public async Task MissingUsageKeepsTheEstimateAndMoneyLimitsRequireATariff()
    {
        using var data = new PrivateSessionTestData();
        using var services = data.OpenServices(CancellationToken, models: [SyntheticChat.Model()]);
        var sessions = services.GetRequiredService<SessionService>();
        var provider = new SyntheticChat.Provider((_, _) => Task.FromResult(new LlmResponseDto("No usage")));
        var (chat, _) = SyntheticChat.Build(sessions, provider);
        var session = Create(sessions);
        var sent = await Send(chat, session, "first");
        Assert.IsNull(sent.ErrorCode);
        var usage = sessions.GetUsage(session.Session.SessionId, null, CancellationToken);
        Assert.IsNull(usage.ReportedTokens);
        Assert.AreEqual(1L, usage.UnreportedCallCount);
        Assert.AreEqual(usage.EstimatedTokens?.Total, usage.BudgetedTokens);
        Assert.IsTrue(usage.BudgetedTokens > 0);

        using var unpricedData = new PrivateSessionTestData();
        using var unpriced = unpricedData.OpenServices(CancellationToken,
            budget: new SessionBudgetOptions { CostLimitMicros = 400, Currency = "USD" }, models: [SyntheticChat.Model(priced: false)]);
        var unpricedSessions = unpriced.GetRequiredService<SessionService>();
        var (blocked, unusedProvider) = SyntheticChat.Build(unpricedSessions);
        var refused = await Send(blocked, Create(unpricedSessions), "unpriced");
        Assert.AreEqual(ChatErrorCode.SessionModelUnavailable, refused.ErrorCode);
        Assert.IsEmpty(unusedProvider.Requests);
    }

    [TestMethod]
    public async Task CancelAfterDispatchLeavesAnUncertainCallAndRetryDoesNotInvokeTheProvider()
    {
        using var data = new PrivateSessionTestData();
        using var services = data.OpenServices(CancellationToken, models: [SyntheticChat.Model()]);
        var sessions = services.GetRequiredService<SessionService>();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var provider = new SyntheticChat.Provider(async (request, token) =>
        {
            entered.SetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, token);
            return SyntheticChat.Reply(request);
        });
        var (chat, _) = SyntheticChat.Build(sessions, provider);
        var session = Create(sessions);
        var requestId = Guid.NewGuid();
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(CancellationToken);
        var operation = Send(chat, session, "cancel", requestId: requestId, cancellationToken: cancel.Token);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(10), CancellationToken);
        cancel.Cancel();
        await Assert.ThrowsAsync<OperationCanceledException>(() => operation);
        var saved = sessions.GetTurn(session.Session.SessionId, requestId, CancellationToken);
        Assert.AreEqual(ChatTurnStatus.Cancelled, saved.Receipt.Status);
        var retry = await Send(chat, session, "cancel", requestId: requestId);
        Assert.AreEqual(ChatErrorCode.SessionTurnInterrupted, retry.ErrorCode);
        Assert.HasCount(1, provider.Requests);
        var usage = sessions.GetUsage(session.Session.SessionId, null, CancellationToken);
        Assert.AreEqual(1L, usage.UncertainCallCount);
        Assert.IsNull(usage.ReportedTokens);
        Assert.IsTrue(usage.BudgetedTokens > 0);
    }

    [TestMethod]
    public async Task ConcurrentDuplicateReturnsPendingAndCompletedRetryReplaysTheOriginalRevision()
    {
        using var data = new PrivateSessionTestData();
        using var services = data.OpenServices(CancellationToken, models: [SyntheticChat.Model()]);
        var sessions = services.GetRequiredService<SessionService>();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var provider = new SyntheticChat.Provider(async (request, token) =>
        {
            entered.SetResult();
            await release.Task.WaitAsync(token);
            return SyntheticChat.Reply(request);
        });
        var (chat, _) = SyntheticChat.Build(sessions, provider);
        var session = Create(sessions);
        var id = Guid.NewGuid();
        var first = Send(chat, session, "same", requestId: id);
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10), CancellationToken);
            var pending = await Send(chat, session, "same", requestId: id);
            Assert.AreEqual(ChatErrorCode.SessionTurnPending, pending.ErrorCode);
            Assert.AreEqual(ChatErrorCode.SessionConflict, (await Send(chat, session, "changed", requestId: id)).ErrorCode);
        }
        finally
        {
            release.SetResult();
        }

        var stored = await first;
        var replay = await Send(chat, session, "same", requestId: id);
        Assert.AreEqual(stored, replay);
        Assert.IsNotNull(replay.RuntimeRevision);
        Assert.IsNotNull(replay.CorrelationId);
        Assert.HasCount(1, provider.Requests);
    }

    [TestMethod]
    public async Task NetworkFailureRetainsAnUncertainEstimateWithoutResendingTheRequest()
    {
        using var data = new PrivateSessionTestData();
        using var services = data.OpenServices(CancellationToken, models: [SyntheticChat.Model()]);
        var sessions = services.GetRequiredService<SessionService>();
        var provider = new SyntheticChat.Provider((_, _) =>
            Task.FromException<LlmResponseDto>(new LlmClientException(ChatErrorCode.NetworkError)));
        var (chat, _) = SyntheticChat.Build(sessions, provider);
        var session = Create(sessions);
        var requestId = Guid.NewGuid();
        var failure = await Send(chat, session, "ambiguous network outcome", requestId: requestId);
        Assert.AreEqual(ChatErrorCode.NetworkError, failure.ErrorCode);
        Assert.AreEqual(ChatTurnStatus.Failed, failure.Turn?.Status);
        var replay = await Send(chat, session, "ambiguous network outcome", requestId: requestId);
        Assert.AreEqual(failure, replay);
        Assert.HasCount(1, provider.Requests);
        var usage = sessions.GetUsage(session.Session.SessionId, null, CancellationToken);
        Assert.AreEqual(1L, usage.UncertainCallCount);
        Assert.IsNull(usage.ReportedTokens);
        Assert.AreEqual(usage.EstimatedTokens?.Total, usage.BudgetedTokens);
    }

    [TestMethod]
    public async Task LegacyChatUsesSinglePromptWithoutOpeningASession()
    {
        using var data = new PrivateSessionTestData();
        using var configuration = new ConfigurationManager();
        var services = new ServiceCollection();
        services.AddSingleton(data.Paths);
        services.AddSessions(configuration);
        using var providerServices = services.BuildServiceProvider();
        var (chat, provider) = SyntheticChat.Build(providerServices.GetRequiredService<SessionService>());
        var response = await chat.ExecuteAsync(new ChatRequestDto("legacy"), Guid.NewGuid(), CancellationToken);
        Assert.AreEqual("Reply legacy", response.Text);
        Assert.IsNull(response.Turn);
        Assert.IsNull(provider.Requests.Single().MaxOutputTokens);
        Assert.IsEmpty(provider.Requests.Single().History);
        Assert.IsFalse(Directory.Exists(Path.Combine(data.Paths.RootPath, "Sessions")));
    }

    private SessionDetailDto Create(SessionService sessions) =>
        sessions.Create(new CreateSessionRequestDto(Guid.NewGuid()), "Test session", CancellationToken).Detail;

    private Task<ChatResponseDto> Send(PromptOrchestrator chat, SessionDetailDto session, string prompt, Guid? historyId = null,
        HistoryBranchDto? branch = null, string? moduleId = null, Guid? requestId = null, CancellationToken? cancellationToken = null) =>
        chat.ExecuteAsync(new ChatRequestDto(prompt)
        {
            SessionId = session.Session.SessionId,
            HistoryId = historyId,
            ModuleId = moduleId,
            RequestId = requestId ?? Guid.NewGuid(),
            Branch = branch
        }, Guid.NewGuid(), cancellationToken ?? CancellationToken);
}
