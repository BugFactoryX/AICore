namespace AICore.Tests.Sessions;

[TestClass]
public sealed class SessionFinalizationTests(TestContext context)
{
    private CancellationToken CancellationToken => context.CancellationToken;

    [TestMethod]
    [DataRow(FinalizationStep.Turn, StorageFault.BeforeCommit)]
    [DataRow(FinalizationStep.Usage, StorageFault.BeforeCommit)]
    [DataRow(FinalizationStep.Turn, StorageFault.AfterCommit)]
    [DataRow(FinalizationStep.Usage, StorageFault.AfterCommit)]
    [DataRow(FinalizationStep.Turn, StorageFault.ContentionAfterCommit)]
    [DataRow(FinalizationStep.Usage, StorageFault.ContentionAfterCommit)]
    [DataRow(FinalizationStep.Turn, StorageFault.ReadbackContention)]
    [DataRow(FinalizationStep.Usage, StorageFault.ReadbackContention)]
    public async Task RecoversFinalizationWithoutRepeatingTheProviderOrLedger(FinalizationStep step, StorageFault fault)
    {
        using var data = new PrivateSessionTestData();
        var requestId = Guid.NewGuid();
        var probe = new CommitProbe(requestId, step, fault);
        using var services = data.OpenServices(CancellationToken, budget: new SessionBudgetOptions { MaxTokens = 500 },
            models: [SyntheticChat.Model()], commitFinalization: probe.Commit);
        var sessions = services.GetRequiredService<SessionService>();
        var (chat, provider) = SyntheticChat.Build(sessions);
        var (_, request) = Start(sessions, requestId);
        var correlationId = Guid.NewGuid();

        var response = await chat.ExecuteAsync(request, correlationId, CancellationToken);
        var replay = await chat.ExecuteAsync(request, Guid.NewGuid(), CancellationToken);

        Assert.AreEqual(ChatTurnStatus.Completed, response.Turn?.Status);
        Assert.AreEqual("Reply synthetic", response.Text);
        Assert.AreEqual(correlationId, response.CorrelationId);
        Assert.AreEqual(response, replay);
        Assert.HasCount(1, provider.Requests);
        Assert.AreEqual(fault == StorageFault.BeforeCommit ? 2 : 1, probe.Attempts);
        Assert.AreEqual(fault == StorageFault.ReadbackContention ? 2 : 1, probe.ReadbackAttempts);
        Assert.HasCount(probe.Attempts, probe.LedgerAtCommit);
        var stored = Ledger(data, SessionDataScope.Interactive, requestId).Single();
        Assert.IsTrue(probe.LedgerAtCommit.All(entry => entry == stored));
        AssertRecordedCall(stored);
        AssertTranscript(sessions, request, assistantEntries: 1);
        var usage = sessions.GetUsage(request.SessionId!.Value, request.HistoryId, CancellationToken);
        Assert.AreEqual(1L, usage.ReportedCallCount);
        Assert.AreEqual(0L, usage.ReservedCallCount);
        Assert.AreEqual(new ModelTokensDto(50, 10, 60), usage.ReportedTokens);
        Assert.AreEqual(60L, usage.BudgetedTokens);
        Assert.AreEqual(new SessionMoneyDto("USD", 60), usage.EstimatedCosts.Single());
        Assert.AreEqual(440L, sessions.GetUsage(request.SessionId.Value, null, CancellationToken).RemainingTokens);

        var next = request with { RequestId = Guid.NewGuid(), Prompt = "continue" };
        var following = await chat.ExecuteAsync(next, Guid.NewGuid(), CancellationToken);
        Assert.AreEqual(ChatTurnStatus.Completed, following.Turn?.Status);
        Assert.AreEqual("Reply continue", following.Text);
        Assert.HasCount(2, provider.Requests);
        Assert.HasCount(1, Ledger(data, SessionDataScope.Interactive, requestId));
        Assert.HasCount(1, Ledger(data, SessionDataScope.Interactive, next.RequestId!.Value));
    }

    [TestMethod]
    [DataRow(FinalizationStep.Turn, StorageFault.Constraint, 1)]
    [DataRow(FinalizationStep.Usage, StorageFault.Constraint, 1)]
    [DataRow(FinalizationStep.Turn, StorageFault.PersistentContention, 3)]
    [DataRow(FinalizationStep.Usage, StorageFault.PersistentContention, 3)]
    [DataRow(FinalizationStep.Turn, StorageFault.ExpiredDeadline, 1)]
    [DataRow(FinalizationStep.Usage, StorageFault.ExpiredDeadline, 1)]
    public async Task FailedFinalizationStopsWithTheExistingRecoveryState(FinalizationStep step, StorageFault fault, int attempts)
    {
        using var data = new PrivateSessionTestData();
        var requestId = Guid.NewGuid();
        var probe = new CommitProbe(requestId, step, fault);
        var pending = step == FinalizationStep.Turn;
        ChatRequestDto request;

        using (var original = data.OpenServices(CancellationToken, models: [SyntheticChat.Model()], commitFinalization: probe.Commit,
            storageTimeoutSeconds: fault == StorageFault.ExpiredDeadline ? 1 : null))
        {
            var sessions = original.GetRequiredService<SessionService>();
            var (chat, provider) = SyntheticChat.Build(sessions);
            var (session, started) = Start(sessions, requestId);
            request = started;
            var failure = await chat.ExecuteAsync(request, Guid.NewGuid(), CancellationToken);
            var replay = await chat.ExecuteAsync(request, Guid.NewGuid(), CancellationToken);
            var turn = sessions.GetTurn(session.Session.SessionId, requestId, CancellationToken);

            Assert.AreEqual(ChatErrorCode.SessionStorageUnavailable, failure.ErrorCode);
            Assert.AreEqual(pending ? ChatErrorCode.SessionTurnPending : ChatErrorCode.SessionStorageUnavailable, replay.ErrorCode);
            Assert.AreEqual(pending ? ChatTurnStatus.Pending : ChatTurnStatus.Failed, turn.Receipt.Status);
            Assert.AreEqual(attempts, probe.Attempts);
            Assert.HasCount(1, provider.Requests);
            AssertTranscript(sessions, request, assistantEntries: 0);
            var ledger = Ledger(data, SessionDataScope.Interactive, requestId).Single();
            Assert.AreEqual(pending ? ModelCallStatus.Recorded : ModelCallStatus.Reserved, ledger.Status);
            if (pending)
            {
                var following = await chat.ExecuteAsync(request with { RequestId = Guid.NewGuid() }, Guid.NewGuid(), CancellationToken);
                Assert.AreEqual(ChatErrorCode.SessionConflict, following.ErrorCode);
                Assert.HasCount(1, provider.Requests);
            }
            else
            {
                Assert.IsNull(ledger.ReportedTotal);
                Assert.IsNull(ledger.ReportedModel);
            }
        }

        using var restarted = data.OpenServices(CancellationToken, models: [SyntheticChat.Model()]);
        var reopened = restarted.GetRequiredService<SessionService>();
        var (afterRestart, newProvider) = SyntheticChat.Build(reopened);
        var recovered = await afterRestart.ExecuteAsync(request, Guid.NewGuid(), CancellationToken);
        Assert.AreEqual(pending ? ChatTurnStatus.Interrupted : ChatTurnStatus.Failed, recovered.Turn?.Status);
        Assert.AreEqual(pending ? ChatErrorCode.SessionTurnInterrupted : ChatErrorCode.SessionStorageUnavailable, recovered.ErrorCode);
        Assert.IsEmpty(newProvider.Requests);
        AssertTranscript(reopened, request, assistantEntries: 0);
        Assert.AreEqual(pending ? ModelCallStatus.Recorded : ModelCallStatus.Uncertain,
            Ledger(data, SessionDataScope.Interactive, requestId).Single().Status);
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void SameSettlementIsSuccessfulAndDifferentPayloadIsRejected(bool reportUsage)
    {
        using var data = new PrivateSessionTestData();
        using var services = data.OpenServices(CancellationToken, models: [SyntheticChat.Model()]);
        var sessions = services.GetRequiredService<SessionService>();
        var (session, request) = Start(sessions, Guid.NewGuid());
        var route = new ModelRouteDto("test", "test", "Synthetic", "test-model");
        var turn = sessions.BeginTurn(new ChatTurnStart(session.Session.SessionId, session.MainHistoryId, request.RequestId!.Value,
            route, request.Prompt), CancellationToken);
        var estimate = new ModelTokensDto(80, 16, 96);
        var tariff = sessions.GetModelPolicy(route, useChatGpt: false).Tariff;
        var reserved = sessions.ReserveCall(turn.Receipt, estimate, estimate, tariff, CancellationToken).Call;
        var reported = reportUsage ? new ModelTokensDto(50, 10, 60) : null;
        var status = reportUsage ? ModelCallStatus.Recorded : ModelCallStatus.Uncertain;
        sessions.SettleCall(reserved, status, reported, "provider-model", 42, tariff, CancellationToken);
        sessions.SettleCall(reserved, status, reported, "provider-model", 42, tariff, CancellationToken);

        var changed = Assert.ThrowsExactly<SessionException>(() =>
            sessions.SettleCall(reserved, status, reported, "provider-model", 43, tariff, CancellationToken));
        Assert.AreEqual(SessionErrorCode.Conflict, changed.Code);
        changed = Assert.ThrowsExactly<SessionException>(() =>
            sessions.SettleCall(reserved, status, reported, "different-model", 42, tariff, CancellationToken));
        Assert.AreEqual(SessionErrorCode.Conflict, changed.Code);
        changed = Assert.ThrowsExactly<SessionException>(() =>
            sessions.SettleCall(reserved, status, new ModelTokensDto(49, 10, 59), "provider-model", 42, tariff, CancellationToken));
        Assert.AreEqual(SessionErrorCode.Conflict, changed.Code);
        changed = Assert.ThrowsExactly<SessionException>(() =>
            sessions.SettleCall(reserved, ModelCallStatus.NotDispatched, reported, "provider-model", 42, tariff, CancellationToken));
        Assert.AreEqual(SessionErrorCode.Conflict, changed.Code);

        var usage = sessions.GetUsage(session.Session.SessionId, null, CancellationToken);
        var saved = Ledger(data, SessionDataScope.Interactive, request.RequestId.Value).Single();
        Assert.AreEqual(reserved.CallId, saved.CallId);
        Assert.AreEqual(status, saved.Status);
        Assert.AreEqual(42L, saved.DurationMilliseconds);
        Assert.AreEqual("provider-model", saved.ReportedModel);
        Assert.AreEqual(reportUsage ? 60L : 96L, usage.BudgetedTokens);
        Assert.AreEqual(reportUsage ? 60L : 96L, usage.EstimatedCosts.Single().AmountMicros);
        Assert.AreEqual(reported, usage.ReportedTokens);
        Assert.AreEqual(reported?.Total, saved.ReportedTotal);
        Assert.AreEqual(0L, usage.ReservedCallCount);
        AssertTranscript(sessions, request, assistantEntries: 0);
    }

    [TestMethod]
    public void RepeatedUndispatchedSettlementReleasesTheReservationWithoutCharging()
    {
        using var data = new PrivateSessionTestData();
        using var services = data.OpenServices(CancellationToken, budget: new SessionBudgetOptions { MaxTokens = 200 },
            models: [SyntheticChat.Model()]);
        var sessions = services.GetRequiredService<SessionService>();
        var (session, request) = Start(sessions, Guid.NewGuid());
        var route = new ModelRouteDto("test", "test", "Synthetic", "test-model");
        var turn = sessions.BeginTurn(new ChatTurnStart(session.Session.SessionId, session.MainHistoryId, request.RequestId!.Value,
            route, request.Prompt), CancellationToken);
        var estimate = new ModelTokensDto(80, 16, 96);
        var tariff = sessions.GetModelPolicy(route, useChatGpt: false).Tariff;
        var reserved = sessions.ReserveCall(turn.Receipt, estimate, estimate, tariff, CancellationToken).Call;
        Assert.AreEqual(104L, sessions.GetUsage(session.Session.SessionId, null, CancellationToken).RemainingTokens);

        sessions.SettleCall(reserved, ModelCallStatus.NotDispatched, null, null, 2, tariff, CancellationToken);
        sessions.SettleCall(reserved, ModelCallStatus.NotDispatched, null, null, 2, tariff, CancellationToken);
        var usage = sessions.GetUsage(session.Session.SessionId, null, CancellationToken);
        var saved = Ledger(data, SessionDataScope.Interactive, request.RequestId.Value).Single();
        Assert.AreEqual(reserved.CallId, saved.CallId);
        Assert.AreEqual(ModelCallStatus.NotDispatched, saved.Status);
        Assert.AreEqual(200L, usage.RemainingTokens);
        Assert.AreEqual(0L, usage.ReservedCallCount);
        Assert.AreEqual(0L, usage.UnreportedCallCount);
        Assert.IsNull(usage.ReportedTokens);
        Assert.IsEmpty(usage.EstimatedCosts);
        AssertTranscript(sessions, request, assistantEntries: 0);
    }

    [TestMethod]
    public async Task CancellationBeforeProviderCanRetryTheCancelledTurnWrite()
    {
        using var data = new PrivateSessionTestData();
        var requestId = Guid.NewGuid();
        var probe = new CommitProbe(requestId, FinalizationStep.Turn, StorageFault.BeforeCommit);
        using var services = data.OpenServices(CancellationToken, models: [SyntheticChat.Model()], commitFinalization: probe.Commit);
        var sessions = services.GetRequiredService<SessionService>();
        using var caller = CancellationTokenSource.CreateLinkedTokenSource(CancellationToken);
        var (chat, provider) = SyntheticChat.Build(sessions, beforeModel: caller.Cancel);
        var (session, request) = Start(sessions, requestId);

        await Assert.ThrowsAsync<OperationCanceledException>(() => chat.ExecuteAsync(request, Guid.NewGuid(), caller.Token));

        Assert.AreEqual(ChatTurnStatus.Cancelled, sessions.GetTurn(session.Session.SessionId, requestId, CancellationToken).Receipt.Status);
        Assert.AreEqual(2, probe.Attempts);
        Assert.IsEmpty(provider.Requests);
        Assert.IsEmpty(Ledger(data, SessionDataScope.Interactive, requestId));
        AssertTranscript(sessions, request, assistantEntries: 0);
    }

    [TestMethod]
    public async Task CancellationAfterTheProviderReplyStillSettlesTheCallAndPersistsTheReply()
    {
        using var data = new PrivateSessionTestData();
        var requestId = Guid.NewGuid();
        var probe = new CommitProbe(requestId, FinalizationStep.Usage, StorageFault.BeforeCommit);
        using var services = data.OpenServices(CancellationToken, models: [SyntheticChat.Model()], commitFinalization: probe.Commit);
        var sessions = services.GetRequiredService<SessionService>();
        using var caller = CancellationTokenSource.CreateLinkedTokenSource(CancellationToken);
        var provider = new SyntheticChat.Provider((message, _) =>
        {
            caller.Cancel();
            return Task.FromResult(SyntheticChat.Reply(message));
        });
        var (chat, _) = SyntheticChat.Build(sessions, provider);
        var (_, request) = Start(sessions, requestId);

        var response = await chat.ExecuteAsync(request, Guid.NewGuid(), caller.Token);

        Assert.AreEqual(ChatTurnStatus.Completed, response.Turn?.Status);
        Assert.HasCount(1, provider.Requests);
        Assert.AreEqual(2, probe.Attempts);
        AssertRecordedCall(Ledger(data, SessionDataScope.Interactive, requestId).Single());
        AssertTranscript(sessions, request, assistantEntries: 1);
    }

    [TestMethod]
    public async Task WriterContentionCanClearAfterTheFirstWaitWithinTheStorageDeadline()
    {
        using var data = new PrivateSessionTestData();
        using var services = data.OpenServices(CancellationToken, models: [SyntheticChat.Model()], storageTimeoutSeconds: 9);
        var sessions = services.GetRequiredService<SessionService>();
        var requestId = Guid.NewGuid();
        var (_, request) = Start(sessions, requestId);
        var providerReply = new TaskCompletionSource<LlmResponseDto>(TaskCreationOptions.RunContinuationsAsynchronously);
        var provider = new SyntheticChat.Provider((_, token) => providerReply.Task.WaitAsync(token));
        var (chat, _) = SyntheticChat.Build(sessions, provider);
        using var writer = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = data.Paths.GetSessionDatabaseFile(SessionDataScope.Interactive),
            Mode = SqliteOpenMode.ReadWrite,
            Pooling = false
        }.ToString());
        writer.Open();
        var response = chat.ExecuteAsync(request, Guid.NewGuid(), CancellationToken);
        ChatResponseDto completed;
        try
        {
            Assert.HasCount(1, provider.Requests);
            using (writer.BeginTransaction(deferred: false))
            {
                providerReply.SetResult(SyntheticChat.Reply(provider.Requests.Single()));
                await Task.Delay(TimeSpan.FromSeconds(4), CancellationToken);
                Assert.IsFalse(response.IsCompleted);
            }
        }
        finally
        {
            if (!providerReply.Task.IsCompleted)
            {
                providerReply.SetCanceled();
            }

            completed = await response;
        }

        Assert.AreEqual(ChatTurnStatus.Completed, completed.Turn?.Status);
        Assert.HasCount(1, provider.Requests);
        AssertRecordedCall(Ledger(data, SessionDataScope.Interactive, requestId).Single());
        AssertTranscript(sessions, request, assistantEntries: 1);
    }

    [TestMethod]
    public async Task ParallelReplayAndBenchmarkScopeDoNotReuseTheOtherConversation()
    {
        using var data = new PrivateSessionTestData();
        var requestId = Guid.NewGuid();
        var probe = new CommitProbe(requestId, FinalizationStep.Turn, StorageFault.BeforeCommit);
        using var interactive = data.OpenServices(CancellationToken, models: [SyntheticChat.Model()], commitFinalization: probe.Commit);
        using var benchmark = data.OpenServices(CancellationToken, SessionDataScope.Benchmark, models: [SyntheticChat.Model()]);
        var firstSessions = interactive.GetRequiredService<SessionService>();
        var benchmarkSessions = benchmark.GetRequiredService<SessionService>();
        var (_, interactiveRequest) = Start(firstSessions, requestId);
        var (_, benchmarkRequest) = Start(benchmarkSessions, requestId);
        benchmarkRequest = benchmarkRequest with { Prompt = "benchmark" };
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var firstProvider = new SyntheticChat.Provider(async (message, token) =>
        {
            entered.SetResult();
            await release.Task.WaitAsync(token);
            return SyntheticChat.Reply(message);
        });
        var (chat, _) = SyntheticChat.Build(firstSessions, firstProvider);
        var (otherChat, otherProvider) = SyntheticChat.Build(benchmarkSessions);
        var initial = chat.ExecuteAsync(interactiveRequest, Guid.NewGuid(), CancellationToken);

        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10), CancellationToken);
            var duplicate = await chat.ExecuteAsync(interactiveRequest, Guid.NewGuid(), CancellationToken);
            var other = await otherChat.ExecuteAsync(benchmarkRequest, Guid.NewGuid(), CancellationToken);

            Assert.AreEqual(ChatErrorCode.SessionTurnPending, duplicate.ErrorCode);
            Assert.AreEqual("Reply benchmark", other.Text);
            var rejected = Assert.ThrowsExactly<SessionException>(() =>
                benchmarkSessions.GetTurn(interactiveRequest.SessionId!.Value, requestId, CancellationToken));
            Assert.AreEqual(SessionErrorCode.NotFound, rejected.Code);
        }
        finally
        {
            release.SetResult();
            await initial;
        }

        var first = await chat.ExecuteAsync(interactiveRequest, Guid.NewGuid(), CancellationToken);
        Assert.AreEqual("Reply synthetic", first.Text);
        Assert.AreEqual(2, probe.Attempts);
        Assert.HasCount(1, firstProvider.Requests);
        Assert.HasCount(1, otherProvider.Requests);
        AssertRecordedCall(Ledger(data, SessionDataScope.Interactive, requestId).Single());
        AssertRecordedCall(Ledger(data, SessionDataScope.Benchmark, requestId).Single());
        AssertTranscript(firstSessions, interactiveRequest, assistantEntries: 1);
        AssertTranscript(benchmarkSessions, benchmarkRequest, assistantEntries: 1);
    }

    private (SessionDetailDto Session, ChatRequestDto Request) Start(SessionService sessions, Guid requestId)
    {
        var session = sessions.Create(new CreateSessionRequestDto(Guid.NewGuid()), "finalization", CancellationToken).Detail;
        var request = new ChatRequestDto("synthetic")
        {
            SessionId = session.Session.SessionId,
            HistoryId = session.MainHistoryId,
            RequestId = requestId
        };
        return (session, request);
    }

    private void AssertTranscript(SessionService sessions, ChatRequestDto request, int assistantEntries)
    {
        var entries = sessions.GetEntries(request.SessionId!.Value, request.HistoryId!.Value, null, null, CancellationToken)
            .Items.Where(entry => entry.RequestId == request.RequestId).ToArray();
        Assert.HasCount(assistantEntries + 1, entries);
        Assert.AreEqual(HistoryEntryRole.User, entries[0].Role);
        Assert.AreEqual(request.Prompt, entries[0].Content);
        Assert.AreEqual(assistantEntries, entries.Count(entry => entry.Role == HistoryEntryRole.Assistant));
    }

    private static void AssertRecordedCall(LedgerRow stored)
    {
        Assert.AreEqual(ModelCallStatus.Recorded, stored.Status);
        Assert.AreEqual(50L, stored.ReportedInput);
        Assert.AreEqual(10L, stored.ReportedOutput);
        Assert.AreEqual(60L, stored.ReportedTotal);
        Assert.AreEqual(60L, stored.CostMicros);
        Assert.AreEqual("USD", stored.Currency);
        Assert.AreEqual("test-pricing-v1", stored.PricingRevision);
        Assert.AreEqual("test-model-reported", stored.ReportedModel);
        Assert.IsTrue(stored.DurationMilliseconds is >= 0);
    }

    private static LedgerRow[] Ledger(PrivateSessionTestData data, SessionDataScope scope, Guid requestId)
    {
        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = data.Paths.GetSessionDatabaseFile(scope),
            Mode = SqliteOpenMode.ReadOnly,
            Pooling = false
        }.ToString());
        connection.Open();
        return ReadLedger(connection, null, requestId);
    }

    private static LedgerRow[] ReadLedger(SqliteConnection connection, SqliteTransaction? transaction, Guid requestId)
    {
        using var command = SessionDatabase.Command(connection, transaction, """
            SELECT id, status, reported_input, reported_output, reported_total, estimated_total,
                   cost_currency, cost_micros, pricing_revision, duration_ms, reported_model_id
            FROM model_calls WHERE request_id = $id;
            """, ("$id", requestId));
        using var reader = command.ExecuteReader();
        var rows = new List<LedgerRow>();
        while (reader.Read())
        {
            rows.Add(new LedgerRow(reader.GetGuid(0), (ModelCallStatus)reader.GetInt32(1),
                ReadNumber(reader, 2), ReadNumber(reader, 3), ReadNumber(reader, 4), ReadNumber(reader, 5),
                reader.IsDBNull(6) ? null : reader.GetString(6), ReadNumber(reader, 7),
                reader.IsDBNull(8) ? null : reader.GetString(8), ReadNumber(reader, 9), reader.IsDBNull(10) ? null : reader.GetString(10)));
        }

        return rows.ToArray();
    }

    private static long? ReadNumber(SqliteDataReader reader, int ordinal) => reader.IsDBNull(ordinal) ? null : reader.GetInt64(ordinal);

    public enum FinalizationStep
    {
        Turn,
        Usage
    }

    public enum StorageFault
    {
        BeforeCommit,
        AfterCommit,
        ContentionAfterCommit,
        ReadbackContention,
        Constraint,
        PersistentContention,
        ExpiredDeadline
    }

    private sealed record LedgerRow(Guid CallId, ModelCallStatus Status, long? ReportedInput, long? ReportedOutput, long? ReportedTotal,
        long? EstimatedTotal, string? Currency, long? CostMicros, string? PricingRevision, long? DurationMilliseconds, string? ReportedModel);

    private sealed class CommitProbe(Guid requestId, FinalizationStep step, StorageFault fault)
    {
        private const int SqliteBusy = 5;
        private const int SqliteIoError = 10;
        private const int SqliteConstraint = 19;
        private bool _targetCommitted;

        public int Attempts { get; private set; }
        public int ReadbackAttempts { get; private set; }
        public List<LedgerRow> LedgerAtCommit { get; } = [];

        public void Commit(SqliteTransaction transaction, CancellationToken cancellationToken)
        {
            var connection = transaction.Connection ?? throw new InvalidOperationException("The test transaction has no connection.");
            if (new SqliteConnectionStringBuilder(connection.ConnectionString).Mode == SqliteOpenMode.ReadOnly)
            {
                ReadbackAttempts++;
                if (ReadbackAttempts == 1 && fault == StorageFault.ReadbackContention)
                {
                    throw new SqliteException("Synthetic contention on the verification read.", SqliteBusy);
                }

                transaction.Commit();
                return;
            }

            if (_targetCommitted)
            {
                transaction.Commit();
                return;
            }

            using var read = SessionDatabase.Command(connection, transaction, "SELECT status FROM turns WHERE request_id = $id;", ("$id", requestId));
            var status = read.ExecuteScalar();
            if (status is not long value || (value == (int)ChatTurnStatus.Pending) != (step == FinalizationStep.Usage))
            {
                transaction.Commit();
                return;
            }

            Attempts++;
            LedgerAtCommit.AddRange(ReadLedger(connection, transaction, requestId));
            if (fault == StorageFault.PersistentContention || (fault == StorageFault.BeforeCommit && Attempts == 1))
            {
                throw new SqliteException("Synthetic SQLite writer contention.", SqliteBusy);
            }

            if (fault == StorageFault.Constraint)
            {
                throw new SqliteException("Synthetic permanent constraint failure.", SqliteConstraint);
            }

            if (fault == StorageFault.ExpiredDeadline)
            {
                Assert.IsTrue(cancellationToken.WaitHandle.WaitOne(TimeSpan.FromSeconds(10)));
                throw new SqliteException("Synthetic contention after the storage deadline.", SqliteBusy);
            }

            transaction.Commit();
            _targetCommitted = true;
            if (Attempts == 1 && fault is StorageFault.AfterCommit or StorageFault.ContentionAfterCommit or StorageFault.ReadbackContention)
            {
                throw new SqliteException("Synthetic acknowledgement loss after SQLite commit.",
                    fault == StorageFault.ContentionAfterCommit ? SqliteBusy : SqliteIoError);
            }
        }
    }
}
