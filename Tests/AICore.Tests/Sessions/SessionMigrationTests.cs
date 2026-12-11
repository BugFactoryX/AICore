namespace AICore.Tests.Sessions;

[TestClass]
public sealed class SessionMigrationTests(TestContext context)
{
    private CancellationToken CancellationToken => context.CancellationToken;

    [TestMethod]
    public void SchemaUpgradePreservesPreciseTextUsageAndRequestIdentity()
    {
        using var data = new PrivateSessionTestData();
        ChatTurnStart request;
        using (var original = data.OpenServices(CancellationToken))
        {
            var sessions = original.GetRequiredService<SessionService>();
            var session = sessions.Create(new CreateSessionRequestDto(Guid.NewGuid(), "Legacy"), "Default", CancellationToken).Detail;
            request = new ChatTurnStart(session.Session.SessionId, session.MainHistoryId, Guid.NewGuid(), PrivateSessionTestData.Route, "  Legacy user\n");
            Assert.AreEqual(ChatTurnStatus.Pending, sessions.BeginTurn(request, CancellationToken).Receipt.Status);
            var call = new ModelCall(Guid.NewGuid(), request.SessionId, request.RequestId, ModelCallStatus.Recorded,
                new ModelTokensDto(12, 4, 16, 3, 1));
            Assert.AreEqual(call, sessions.RecordCall(call, CancellationToken));
            Assert.AreEqual(ChatTurnStatus.Completed, sessions.FinishTurn(new ChatTurnFinish(request.SessionId, request.RequestId,
                ChatTurnStatus.Completed, new ChatResponseDto("  Legacy answer\n")), CancellationToken).Receipt.Status);
        }

        using (var connection = OpenDatabase(data.Paths))
        using (var command = connection.CreateCommand())
        {
            command.CommandText = """
                ALTER TABLE turns DROP COLUMN requested_history_id;
                ALTER TABLE turns DROP COLUMN requested_branch_purpose;
                ALTER TABLE turns DROP COLUMN requested_branch_scope;
                ALTER TABLE model_calls DROP COLUMN reported_cache_write;
                ALTER TABLE model_calls DROP COLUMN estimated_cache_write;
                ALTER TABLE model_calls DROP COLUMN duration_ms;
                ALTER TABLE model_calls DROP COLUMN reported_model_id;
                PRAGMA user_version = 1;
                """;
            command.ExecuteNonQuery();
        }

        using var current = data.OpenServices(CancellationToken);
        var upgraded = current.GetRequiredService<SessionService>();
        var replay = upgraded.AdmitTurn(request, CancellationToken);
        Assert.IsFalse(replay.Created);
        Assert.AreEqual(ChatTurnStatus.Completed, replay.Turn.Receipt.Status);
        Assert.AreEqual("  Legacy answer\n", replay.Turn.Response?.Text);
        Assert.AreEqual(request.Prompt, upgraded.GetEntries(request.SessionId, request.HistoryId, null, null, CancellationToken).Items[0].Content);
        var usage = upgraded.GetUsage(request.SessionId, null, CancellationToken);
        Assert.AreEqual(new ModelTokensDto(12, 4, 16, 3, 1), usage.ReportedTokens);
        using var migrated = OpenDatabase(data.Paths);
        using var version = migrated.CreateCommand();
        version.CommandText = "PRAGMA user_version;";
        Assert.AreEqual(2L, version.ExecuteScalar());
    }

    [TestMethod]
    public void RestartConvertsOutstandingReservationToUncertainUsage()
    {
        using var data = new PrivateSessionTestData();
        ChatTurnStart request;
        using (var first = data.OpenServices(CancellationToken))
        {
            var sessions = first.GetRequiredService<SessionService>();
            var session = sessions.Create(new CreateSessionRequestDto(Guid.NewGuid()), "Default", CancellationToken).Detail;
            request = new ChatTurnStart(session.Session.SessionId, session.MainHistoryId, Guid.NewGuid(), PrivateSessionTestData.Route, "Unfinished");
            var turn = sessions.BeginTurn(request, CancellationToken).Receipt;
            var estimate = new ModelTokensDto(50, 16, 66);
            var reservation = sessions.ReserveCall(turn, estimate, estimate, tariff: null, CancellationToken);
            Assert.AreEqual(ModelCallStatus.Reserved, reservation.Call.Status);
        }

        using var restarted = data.OpenServices(CancellationToken);
        var recovered = restarted.GetRequiredService<SessionService>();
        var turnAfterRestart = recovered.GetTurn(request.SessionId, request.RequestId, CancellationToken);
        Assert.AreEqual(ChatTurnStatus.Interrupted, turnAfterRestart.Receipt.Status);
        var usage = recovered.GetUsage(request.SessionId, null, CancellationToken);
        Assert.AreEqual(0L, usage.ReservedCallCount);
        Assert.AreEqual(1L, usage.UncertainCallCount);
        Assert.AreEqual(66L, usage.BudgetedTokens);
        Assert.IsNull(usage.ReportedTokens);
        Assert.AreEqual(request.Prompt, recovered.GetEntries(request.SessionId, request.HistoryId, null, null, CancellationToken).Items.Single().Content);
    }

    [TestMethod]
    public void VersionedTariffPricesCachedInputAndCacheWritesSeparately()
    {
        var tariff = new SessionTariff(new SessionTariffOptions
        {
            Currency = "USD",
            Revision = "test-cache-rates",
            Source = new Uri("https://example.test/tariff"),
            MaxInputTokens = 8000,
            InputMicrosPerMillion = 1_000_000,
            CachedInputMicrosPerMillion = 50_000,
            CacheWriteMicrosPerMillion = 1_250_000,
            OutputMicrosPerMillion = 5_000_000
        });
        Assert.AreEqual(new SessionMoneyDto("USD", 3350),
            tariff.Estimate(new ModelTokensDto(4000, 200, 4200, 2000, CacheWriteInput: 1000)));
        Assert.AreEqual(new SessionMoneyDto("USD", 6000), tariff.Estimate(new ModelTokensDto(4000, 200, 4200)));
        Assert.IsNull(tariff.Estimate(new ModelTokensDto(8001, 200, 8201)));
    }

    [TestMethod]
    public async Task UsageRowRetainsRouteReportedModelAndElapsedTime()
    {
        using var data = new PrivateSessionTestData();
        using var services = data.OpenServices(CancellationToken, models: [SyntheticChat.Model()]);
        var sessions = services.GetRequiredService<SessionService>();
        var session = sessions.Create(new CreateSessionRequestDto(Guid.NewGuid()), "Test", CancellationToken).Detail;
        var (chat, provider) = SyntheticChat.Build(sessions);
        var result = await chat.ExecuteAsync(new ChatRequestDto("Recorded call")
        {
            SessionId = session.Session.SessionId,
            RequestId = Guid.NewGuid()
        }, Guid.NewGuid(), CancellationToken);
        Assert.IsNull(result.ErrorCode);
        Assert.HasCount(1, provider.Requests);
        using var database = OpenDatabase(data.Paths);
        using var query = database.CreateCommand();
        query.CommandText = """
            SELECT t.provider, t.model_id, t.connection_id, c.reported_model_id, c.duration_ms, c.pricing_revision
            FROM model_calls c JOIN turns t ON t.session_id = c.session_id AND t.request_id = c.request_id;
            """;
        using var reader = query.ExecuteReader();
        Assert.IsTrue(reader.Read());
        Assert.AreEqual("Synthetic", reader.GetString(0));
        Assert.AreEqual("test-model", reader.GetString(1));
        Assert.AreEqual("test", reader.GetString(2));
        Assert.AreEqual("test-model-reported", reader.GetString(3));
        Assert.IsTrue(reader.GetInt64(4) >= 0);
        Assert.AreEqual("test-pricing-v1", reader.GetString(5));
        Assert.IsFalse(reader.Read());
    }

    private static SqliteConnection OpenDatabase(LocalDataPaths paths)
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = paths.GetSessionDatabaseFile(SessionDataScope.Interactive),
            Mode = SqliteOpenMode.ReadWrite,
            Pooling = false
        }.ToString());
        try
        {
            connection.Open();
            return connection;
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }
}
