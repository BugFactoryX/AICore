namespace AICore.Tests.Sessions;

[TestClass]
public sealed class SessionPersistenceTests(TestContext context)
{
    private CancellationToken CancellationToken => context.CancellationToken;

    [TestMethod]
    public void CreateRetriesReturnExistingSessionAndUpdatesRequireCurrentVersion()
    {
        using var data = new PrivateSessionTestData();
        using var services = data.OpenServices(CancellationToken);
        var sessions = services.GetRequiredService<SessionService>();
        var requestId = Guid.NewGuid();
        var created = sessions.Create(new CreateSessionRequestDto(requestId, "  Original title  "), "Default", CancellationToken);
        var id = created.Detail.Session.SessionId;
        Assert.IsTrue(created.Created);
        Assert.AreEqual("Original title", created.Detail.Session.Title);
        Assert.AreEqual(HistoryPurpose.Main, created.Detail.Histories.Single().Purpose);

        var changed = sessions.Update(id, new UpdateSessionRequestDto(1, "Renamed"), CancellationToken);
        Assert.AreEqual(2L, changed.Session.Version);
        var unchanged = sessions.Update(id, new UpdateSessionRequestDto(2, "Renamed"), CancellationToken);
        Assert.AreEqual(changed.Session, unchanged.Session);
        var repeated = sessions.Create(new CreateSessionRequestDto(requestId, "Original title"), "Other", CancellationToken);
        Assert.IsFalse(repeated.Created);
        Assert.AreEqual(changed.Session, repeated.Detail.Session);
        Expect(SessionErrorCode.Conflict, () => sessions.Create(new CreateSessionRequestDto(requestId, "Other"), "Default", CancellationToken));
        Expect(SessionErrorCode.Conflict, () => sessions.Update(id, new UpdateSessionRequestDto(1, "Stale"), CancellationToken));

        var untitled = new CreateSessionRequestDto(Guid.NewGuid());
        var first = sessions.Create(untitled, "Untitled", CancellationToken);
        Assert.AreEqual(first.Detail.Session, sessions.Create(untitled, "Névtelen", CancellationToken).Detail.Session);
    }

    [TestMethod]
    public void ListCursorWorksForEqualTimestampsAndRejectsMismatchedFilter()
    {
        using var data = new PrivateSessionTestData();
        using var services = data.OpenServices(CancellationToken);
        var sessions = services.GetRequiredService<SessionService>();
        var ids = Enumerable.Range(1, 3).Select(_ => StartSession(sessions).Session.SessionId).ToArray();
        var result = new List<Guid>();
        string? cursor = null;
        do
        {
            var page = sessions.List(SessionStatus.Active, cursor, 1, CancellationToken);
            result.Add(page.Items.Single().SessionId);
            cursor = page.NextCursor;
        }
        while (cursor is not null && result.Count <= ids.Length);

        Assert.IsNull(cursor);
        CollectionAssert.AreEqual(ids.OrderDescending().ToArray(), result.ToArray());
        var first = sessions.List(SessionStatus.Active, null, 1, CancellationToken);
        Assert.IsNotNull(first.NextCursor);
        Expect(SessionErrorCode.InvalidRequest, () => sessions.List(SessionStatus.Archived, first.NextCursor, 1, CancellationToken));
        Expect(SessionErrorCode.InvalidRequest, () => sessions.List(null, "invalid", 1, CancellationToken));
        Expect(SessionErrorCode.InvalidRequest, () => sessions.List(null, null, 101, CancellationToken));
    }

    [TestMethod]
    public void TurnHistoryPreservesOriginalTextAndRetriesAcrossRestart()
    {
        using var data = new PrivateSessionTestData();
        const string prompt = "  Árvíztűrő\r\n\U0001f9e5\n ";
        var response = new ChatResponseDto("  Válasz\nmásodik sor. \n") { CorrelationId = Guid.NewGuid() };
        ChatTurnStart request;
        using (var services = data.OpenServices(CancellationToken))
        {
            var sessions = services.GetRequiredService<SessionService>();
            var detail = StartSession(sessions);
            request = Turn(detail, prompt);
            var pending = sessions.BeginTurn(request, CancellationToken);
            Assert.AreEqual(ChatTurnStatus.Pending, pending.Receipt.Status);
            Assert.AreEqual(pending, sessions.BeginTurn(request, CancellationToken));
            Expect(SessionErrorCode.Conflict, () => sessions.BeginTurn(request with { Prompt = "Changed" }, CancellationToken));
            var complete = sessions.FinishTurn(new ChatTurnFinish(request.SessionId, request.RequestId, ChatTurnStatus.Completed, response), CancellationToken);
            Assert.AreEqual(response, complete.Response);
        }

        using var reopened = data.OpenServices(CancellationToken);
        var restored = reopened.GetRequiredService<SessionService>();
        var finished = restored.BeginTurn(request, CancellationToken);
        Assert.AreEqual(ChatTurnStatus.Completed, finished.Receipt.Status);
        Assert.AreEqual(response, finished.Response);
        Assert.AreEqual(finished, restored.FinishTurn(new ChatTurnFinish(request.SessionId, request.RequestId, ChatTurnStatus.Completed, response), CancellationToken));
        Expect(SessionErrorCode.Conflict, () => restored.FinishTurn(new ChatTurnFinish(request.SessionId, request.RequestId, ChatTurnStatus.Failed), CancellationToken));
        var newest = restored.GetEntries(request.SessionId, request.HistoryId, null, 1, CancellationToken);
        Assert.AreEqual(response.Text, newest.Items.Single().Content);
        Assert.AreEqual(HistoryEntryRole.Assistant, newest.Items.Single().Role);
        Assert.AreEqual(2L, newest.NextCursor);
        var earlier = restored.GetEntries(request.SessionId, request.HistoryId, newest.NextCursor, 1, CancellationToken);
        Assert.AreEqual(prompt, earlier.Items.Single().Content);
        Assert.AreEqual(HistoryEntryRole.User, earlier.Items.Single().Role);
        Assert.IsNull(earlier.NextCursor);
        Assert.AreEqual(PrivateSessionTestData.Route, restored.Get(request.SessionId, CancellationToken).UsedRoutes.Single());
    }

    [TestMethod]
    public void TypedSubHistoriesKeepTheSameSessionUsage()
    {
        using var data = new PrivateSessionTestData();
        var budget = new SessionBudgetDto(500, new SessionMoneyDto("USD", 10_000));
        using var services = data.OpenServices(CancellationToken, budget: new SessionBudgetOptions
        {
            MaxTokens = 500,
            CostLimitMicros = 10_000,
            Currency = "USD"
        });
        var sessions = services.GetRequiredService<SessionService>();
        var detail = StartSession(sessions);
        var main = Turn(detail);
        Assert.AreEqual(ChatTurnStatus.Pending, sessions.BeginTurn(main, CancellationToken).Receipt.Status);
        var mainCall = new ModelCall(Guid.NewGuid(), main.SessionId, main.RequestId, ModelCallStatus.Recorded,
            new ModelTokensDto(10, 4, 14, 2, 1), new ModelTokensDto(Input: 8, Total: 12), new SessionMoneyDto("USD", 80), "p1");
        Assert.AreEqual(mainCall, sessions.RecordCall(mainCall, CancellationToken));
        var anchor = sessions.GetEntries(main.SessionId, main.HistoryId, null, null, CancellationToken).Items.Single();
        var module = sessions.AddHistory(new CreateHistory(main.SessionId, main.HistoryId, HistoryPurpose.Module, "clothing", anchor.EntryId), CancellationToken);
        var task = sessions.AddHistory(new CreateHistory(main.SessionId, module.HistoryId, HistoryPurpose.Task, "comparison"), CancellationToken);
        var segment = sessions.AddHistory(new CreateHistory(main.SessionId, task.HistoryId, HistoryPurpose.ContextSegment), CancellationToken);
        var branch = sessions.AddHistory(new CreateHistory(main.SessionId, segment.HistoryId, HistoryPurpose.BudgetSegment, "limit-v2"), CancellationToken);
        Assert.AreEqual(anchor.EntryId, module.ParentAnchorEntryId);
        Assert.AreEqual(module.HistoryId, task.ParentHistoryId);
        Assert.AreEqual(5, sessions.Get(main.SessionId, CancellationToken).Histories.Length);
        Assert.AreEqual(mainCall.ReportedTokens, sessions.GetUsage(main.SessionId, null, CancellationToken).ReportedTokens);

        var otherRoute = new ModelRouteDto("other-module", "other-connection", "other-provider", "other-model");
        var child = Turn(detail) with { HistoryId = branch.HistoryId, Route = otherRoute };
        Assert.AreEqual(ChatTurnStatus.Pending, sessions.BeginTurn(child, CancellationToken).Receipt.Status);
        CollectionAssert.AreEquivalent(new[] { PrivateSessionTestData.Route, otherRoute }, sessions.Get(main.SessionId, CancellationToken).UsedRoutes);
        var unreported = new ModelCall(Guid.NewGuid(), main.SessionId, child.RequestId, ModelCallStatus.Uncertain,
            EstimatedTokens: new ModelTokensDto(Input: 3, Total: 3), EstimatedCost: new SessionMoneyDto("EUR", 45), PricingRevision: "p2");
        Assert.AreEqual(unreported, sessions.RecordCall(unreported, CancellationToken));
        Assert.AreEqual(unreported, sessions.RecordCall(unreported, CancellationToken));
        Expect(SessionErrorCode.Conflict, () => sessions.RecordCall(unreported with { EstimatedTokens = new ModelTokensDto(Total: 7) }, CancellationToken));

        var usage = sessions.GetUsage(main.SessionId, null, CancellationToken);
        Assert.AreEqual(mainCall.ReportedTokens, usage.ReportedTokens);
        Assert.AreEqual(new ModelTokensDto(Input: 11, Total: 15), usage.EstimatedTokens);
        CollectionAssert.AreEqual(new[] { new SessionMoneyDto("EUR", 45), new SessionMoneyDto("USD", 80) }, usage.EstimatedCosts);
        Assert.AreEqual(1L, usage.ReportedCallCount);
        Assert.AreEqual(1L, usage.UnreportedCallCount);
        Assert.AreEqual(budget, usage.Budget);
        var scoped = sessions.GetUsage(main.SessionId, branch.HistoryId, CancellationToken);
        Assert.IsNull(scoped.ReportedTokens);
        Assert.AreEqual(unreported.EstimatedTokens, scoped.EstimatedTokens);
        Assert.AreEqual(unreported.EstimatedCost, scoped.EstimatedCosts.Single());
    }

    [TestMethod]
    [DataRow(140L, null, 20L, null, null, null, 80L, 140L)]
    [DataRow(null, 140L, null, null, null, null, 80L, 140L)]
    [DataRow(null, null, 20L, 120L, 10L, 20L, 80L, 150L)]
    [DataRow(10L, 4L, 14L, null, null, null, 100L, 14L)]
    [DataRow(null, null, 30L, null, null, null, 100L, 30L)]
    [DataRow(140L, null, null, null, null, null, null, null)]
    public void BudgetCountsKnownUsageAcrossRestart(long? input, long? output, long? total, long? cached, long? reasoning,
        long? cacheWrite, long? estimate, long? expected)
    {
        const long tokenLimit = 150;
        var reported = new ModelTokensDto(input, output, total, cached, reasoning, cacheWrite);
        var estimated = estimate.HasValue ? new ModelTokensDto(Total: estimate) : null;
        using var data = new PrivateSessionTestData();
        SessionDetailDto detail;
        using (var original = data.OpenServices(CancellationToken))
        {
            var sessions = original.GetRequiredService<SessionService>();
            detail = StartSession(sessions);
            var request = Turn(detail);
            Assert.AreEqual(ChatTurnStatus.Pending, sessions.BeginTurn(request, CancellationToken).Receipt.Status);
            var call = new ModelCall(Guid.NewGuid(), request.SessionId, request.RequestId, ModelCallStatus.Recorded, reported, estimated);
            Assert.AreEqual(call, sessions.RecordCall(call, CancellationToken));
            var completed = sessions.FinishTurn(new ChatTurnFinish(request.SessionId, request.RequestId, ChatTurnStatus.Completed,
                new ChatResponseDto("Recorded response")), CancellationToken);
            Assert.AreEqual(ChatTurnStatus.Completed, completed.Receipt.Status);
        }

        using var restarted = data.OpenServices(CancellationToken, budget: new SessionBudgetOptions { MaxTokens = tokenLimit });
        var reopened = restarted.GetRequiredService<SessionService>();
        var usage = reopened.GetUsage(detail.Session.SessionId, null, CancellationToken);
        Assert.AreEqual(reported, usage.ReportedTokens);
        Assert.AreEqual(estimated, usage.EstimatedTokens);
        Assert.AreEqual(expected, usage.BudgetedTokens);
        Assert.AreEqual(expected.HasValue ? Math.Max(0, tokenLimit - expected.Value) : (long?)null, usage.RemainingTokens);

        var next = reopened.BeginTurn(Turn(detail), CancellationToken).Receipt;
        const long nextTokens = 20;
        var nextEstimate = new ModelTokensDto(15, 5, nextTokens);
        if (expected is { } known && known + nextTokens <= tokenLimit)
        {
            var reserved = reopened.ReserveCall(next, nextEstimate, nextEstimate, tariff: null, CancellationToken);
            Assert.AreEqual(ModelCallStatus.Reserved, reserved.Call.Status);
        }
        else
        {
            Expect(SessionErrorCode.BudgetExceeded, () => reopened.ReserveCall(next, nextEstimate, nextEstimate, tariff: null, CancellationToken));
        }
    }

    [TestMethod]
    public void ArchiveAndDeleteRespectAnOpenTurnAndSessionOwnership()
    {
        using var data = new PrivateSessionTestData();
        using var services = data.OpenServices(CancellationToken);
        var sessions = services.GetRequiredService<SessionService>();
        var detail = StartSession(sessions);
        var unrelated = StartSession(sessions);
        var pending = Turn(detail);
        Assert.AreEqual(ChatTurnStatus.Pending, sessions.BeginTurn(pending, CancellationToken).Receipt.Status);
        var version = sessions.Get(pending.SessionId, CancellationToken).Session.Version;
        Expect(SessionErrorCode.Conflict, () => sessions.BeginTurn(Turn(detail), CancellationToken));
        Expect(SessionErrorCode.Conflict, () => sessions.Update(pending.SessionId, new UpdateSessionRequestDto(version, Status: SessionStatus.Archived), CancellationToken));
        Expect(SessionErrorCode.Conflict, () => sessions.Delete(pending.SessionId, version, CancellationToken));
        Expect(SessionErrorCode.NotFound, () => sessions.GetEntries(unrelated.Session.SessionId, pending.HistoryId, null, null, CancellationToken));
        Expect(SessionErrorCode.NotFound, () => sessions.AddHistory(new CreateHistory(unrelated.Session.SessionId, pending.HistoryId, HistoryPurpose.BudgetSegment), CancellationToken));
        var anchor = sessions.GetEntries(pending.SessionId, pending.HistoryId, null, null, CancellationToken).Items.Single();
        Expect(SessionErrorCode.NotFound, () => sessions.AddHistory(new CreateHistory(unrelated.Session.SessionId, unrelated.MainHistoryId,
            HistoryPurpose.ContextSegment, ParentAnchorEntryId: anchor.EntryId), CancellationToken));

        var failed = sessions.FinishTurn(new ChatTurnFinish(pending.SessionId, pending.RequestId, ChatTurnStatus.Cancelled), CancellationToken);
        Assert.AreEqual(ChatTurnStatus.Cancelled, failed.Receipt.Status);
        Expect(SessionErrorCode.Conflict, () => sessions.RecordCall(new ModelCall(Guid.NewGuid(), pending.SessionId, pending.RequestId, ModelCallStatus.Recorded), CancellationToken));
        var current = sessions.Get(pending.SessionId, CancellationToken).Session;
        var archived = sessions.Update(pending.SessionId, new UpdateSessionRequestDto(current.Version, Status: SessionStatus.Archived), CancellationToken);
        Expect(SessionErrorCode.Archived, () => sessions.BeginTurn(Turn(detail), CancellationToken));
        Assert.AreEqual(pending.SessionId, sessions.List(SessionStatus.Archived, null, null, CancellationToken).Items.Single().SessionId);
        var resumed = sessions.Update(pending.SessionId, new UpdateSessionRequestDto(archived.Session.Version, Status: SessionStatus.Active), CancellationToken);
        sessions.Delete(pending.SessionId, resumed.Session.Version, CancellationToken);
        Expect(SessionErrorCode.NotFound, () => sessions.Get(pending.SessionId, CancellationToken));
        Expect(SessionErrorCode.NotFound, () => sessions.GetTurn(pending.SessionId, pending.RequestId, CancellationToken));
        Assert.AreEqual(unrelated.Session.SessionId, sessions.List(null, null, null, CancellationToken).Items.Single().SessionId);
    }

    [TestMethod]
    public async Task ConcurrentDuplicateCreationAndCompetingTurnsRemainConsistent()
    {
        using var data = new PrivateSessionTestData();
        using var services = data.OpenServices(CancellationToken);
        var sessions = services.GetRequiredService<SessionService>();
        var create = new CreateSessionRequestDto(Guid.NewGuid());
        var creations = await Task.WhenAll(Enumerable.Range(1, 8).Select(_ => Task.Run(
            () => sessions.Create(create, "Default", CancellationToken), CancellationToken)));
        var unique = creations.Single(creation => creation.Created).Detail;
        Assert.IsTrue(creations.All(creation => creation.Detail.Session.SessionId == unique.Session.SessionId));
        Assert.AreEqual(unique.Session.SessionId, sessions.List(null, null, null, CancellationToken).Items.Single().SessionId);

        var attempts = await Task.WhenAll(Enumerable.Range(1, 8).Select(_ => Task.Run(() =>
        {
            try
            {
                return sessions.BeginTurn(Turn(unique), CancellationToken);
            }
            catch (SessionException exception) when (exception.Code == SessionErrorCode.Conflict)
            {
                return null;
            }
        }, CancellationToken)));
        var started = attempts.OfType<ChatTurnDetailDto>().Single();
        var entry = sessions.GetEntries(unique.Session.SessionId, unique.MainHistoryId, null, null, CancellationToken).Items.Single();
        Assert.AreEqual(started.Receipt.RequestId, entry.RequestId);
    }

    [TestMethod]
    public void ExclusiveHostLeaseAndRecoveryPreservePendingTurnData()
    {
        using var data = new PrivateSessionTestData();
        ChatTurnStart turn;
        using (var services = data.OpenServices(CancellationToken))
        {
            var sessions = services.GetRequiredService<SessionService>();
            turn = Turn(StartSession(sessions));
            Assert.AreEqual(ChatTurnStatus.Pending, sessions.BeginTurn(turn, CancellationToken).Receipt.Status);
            var call = new ModelCall(Guid.NewGuid(), turn.SessionId, turn.RequestId, ModelCallStatus.Uncertain, EstimatedTokens: new ModelTokensDto(Total: 9));
            Assert.AreEqual(call, sessions.RecordCall(call, CancellationToken));
            Assert.ThrowsExactly<IOException>(() => data.OpenServices(CancellationToken).Dispose());
        }

        using var reopened = data.OpenServices(CancellationToken);
        var recovered = reopened.GetRequiredService<SessionService>();
        var interrupted = recovered.GetTurn(turn.SessionId, turn.RequestId, CancellationToken);
        Assert.AreEqual(ChatTurnStatus.Interrupted, interrupted.Receipt.Status);
        Assert.IsNotNull(interrupted.Receipt.FinishedAtUtc);
        Assert.AreEqual(turn.Prompt, recovered.GetEntries(turn.SessionId, turn.HistoryId, null, null, CancellationToken).Items.Single().Content);
        Assert.AreEqual(9L, recovered.GetUsage(turn.SessionId, null, CancellationToken).EstimatedTokens?.Total);
        Assert.AreEqual(ChatTurnStatus.Pending, recovered.BeginTurn(turn with { RequestId = Guid.NewGuid() }, CancellationToken).Receipt.Status);
    }

    [TestMethod]
    public void InvalidAndCancelledMutationsDoNotCreatePartialRecords()
    {
        using var data = new PrivateSessionTestData();
        using var services = data.OpenServices(CancellationToken);
        var sessions = services.GetRequiredService<SessionService>();
        var detail = StartSession(sessions);
        var request = Turn(detail);
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        Assert.ThrowsExactly<OperationCanceledException>(() => sessions.BeginTurn(request, cancelled.Token));
        Expect(SessionErrorCode.InvalidRequest, () => sessions.BeginTurn(request with { Prompt = " " }, CancellationToken));
        Expect(SessionErrorCode.NotFound, () => sessions.GetTurn(request.SessionId, request.RequestId, CancellationToken));
        Assert.AreEqual(detail.Session, sessions.Get(request.SessionId, CancellationToken).Session);
        Assert.AreEqual(ChatTurnStatus.Pending, sessions.BeginTurn(request, CancellationToken).Receipt.Status);
        Expect(SessionErrorCode.InvalidRequest, () => sessions.FinishTurn(new ChatTurnFinish(request.SessionId, request.RequestId,
            ChatTurnStatus.Completed, new ChatResponseDto("")), CancellationToken));
        var call = new ModelCall(Guid.NewGuid(), request.SessionId, request.RequestId, ModelCallStatus.Recorded,
            new ModelTokensDto(Input: 1, CachedInput: 2), EstimatedCost: new SessionMoneyDto("USD", 50));
        Expect(SessionErrorCode.InvalidRequest, () => sessions.RecordCall(call, CancellationToken));
        Assert.AreEqual(ChatTurnStatus.Pending, sessions.GetTurn(request.SessionId, request.RequestId, CancellationToken).Receipt.Status);
        var usage = sessions.GetUsage(request.SessionId, null, CancellationToken);
        Assert.IsNull(usage.ReportedTokens);
        Assert.IsNull(usage.EstimatedTokens);
        CollectionAssert.AreEqual(Array.Empty<SessionMoneyDto>(), usage.EstimatedCosts);
    }

    [TestMethod]
    public void OnlineBackupContainsCommittedHistoryAndScopesAreSeparate()
    {
        using var data = new PrivateSessionTestData();
        using var live = data.OpenServices(CancellationToken);
        using var benchmark = data.OpenServices(CancellationToken, SessionDataScope.Benchmark);
        var interactive = live.GetRequiredService<SessionService>();
        var benchmarkSessions = benchmark.GetRequiredService<SessionService>();
        var session = StartSession(interactive);
        var turn = Turn(session);
        Assert.AreEqual(ChatTurnStatus.Pending, interactive.BeginTurn(turn, CancellationToken).Receipt.Status);
        var completed = interactive.FinishTurn(new ChatTurnFinish(turn.SessionId, turn.RequestId,
            ChatTurnStatus.Completed, new ChatResponseDto("Backup response")), CancellationToken);
        Expect(SessionErrorCode.NotFound, () => benchmarkSessions.Get(turn.SessionId, CancellationToken));
        var benchmarkDetail = StartSession(benchmarkSessions);
        Expect(SessionErrorCode.NotFound, () => interactive.Get(benchmarkDetail.Session.SessionId, CancellationToken));
        var benchmarkStore = benchmark.GetRequiredService<ISessionStore>();
        Expect(SessionErrorCode.InvalidRequest, () => benchmarkStore.CreateBackup(PrivateSessionTestData.Now, CancellationToken));

        var backup = live.GetRequiredService<ISessionStore>().CreateBackup(PrivateSessionTestData.Now, CancellationToken);
        var interactiveFile = data.Paths.GetSessionDatabaseFile(SessionDataScope.Interactive);
        var sourceDirectory = Path.GetDirectoryName(interactiveFile);
        Assert.IsNotNull(sourceDirectory);
        Assert.AreEqual(Path.Combine(sourceDirectory, "Backups"), Path.GetDirectoryName(backup));
        LocalDataAccess.ValidateFile(backup);

        using var destination = new PrivateSessionTestData();
        var restoredFile = destination.Paths.GetSessionDatabaseFile(SessionDataScope.Interactive);
        var restoredDirectory = Path.GetDirectoryName(restoredFile);
        Assert.IsNotNull(restoredDirectory);
        if (OperatingSystem.IsWindows())
        {
            Directory.CreateDirectory(restoredDirectory);
        }
        else
        {
            Directory.CreateDirectory(restoredDirectory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        File.Copy(backup, restoredFile);
        using var restored = destination.OpenServices(CancellationToken);
        var restoredSessions = restored.GetRequiredService<SessionService>();
        Assert.AreEqual(completed, restoredSessions.GetTurn(turn.SessionId, turn.RequestId, CancellationToken));
    }

    [TestMethod]
    public void CorruptDatabaseIsRejectedAndPreserved()
    {
        using var data = new PrivateSessionTestData();
        data.OpenServices(CancellationToken).Dispose();
        var file = data.Paths.GetSessionDatabaseFile(SessionDataScope.Interactive);
        var invalid = "invalid test database"u8.ToArray();
        File.WriteAllBytes(file, invalid);
        Assert.ThrowsExactly<InvalidDataException>(() => data.OpenServices(CancellationToken).Dispose());
        CollectionAssert.AreEqual(invalid, File.ReadAllBytes(file));
    }

    private SessionDetailDto StartSession(SessionService sessions) =>
        sessions.Create(new CreateSessionRequestDto(Guid.NewGuid()), "Test session", CancellationToken).Detail;

    private static ChatTurnStart Turn(SessionDetailDto session, string prompt = "Test user message") =>
        new(session.Session.SessionId, session.MainHistoryId, Guid.NewGuid(), PrivateSessionTestData.Route, prompt);

    private static void Expect(SessionErrorCode code, Action call) =>
        Assert.AreEqual(code, Assert.ThrowsExactly<SessionException>(call).Code);
}
