namespace AICore.Tests.Benchmark;

[TestClass]
public sealed class StatefulBenchmarkTests(TestContext context)
{
    private const int ContextWindow = 8_192;
    private static readonly JsonSerializerOptions ModelJson = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) }
    };

    [TestMethod]
    [DataRow("page-without-model", 2, 0, ContextWindow)]
    [DataRow("history-isolation", 3, 0, ContextWindow)]
    [DataRow("reopen-session", 4, 3, ContextWindow)]
    [DataRow("context-retention", 4, 0, 4_096)]
    public async Task RunsMeasuredConversationsOverThePublicBenchmarkScope(string caseId, int modelCalls, int restarts, int contextWindow)
    {
        var token = context.CancellationToken;
        var scenario = await new BenchmarkScenarioLoader().LoadAsync("session-dialogue-v2", token);
        var fixture = scenario.Cases.Single(item => item.Id == caseId).Turns;
        Assert.IsNotNull(fixture);
        var seed = AdvancedClothingSeed.Generate(CatalogSeedProfile.Benchmark, token);
        using var index = CreateIndex(seed, fixture, 3);
        var provider = new SyntheticChat.Provider((request, _) => Task.FromResult(Reply(request, fixture)));
        await using var host = new LocalSessionApiFixture(SessionDataScope.Benchmark);
        await StartApiAsync(host, index, provider, token, contextWindow: contextWindow);
        var port = host.Address.Port;
        var restartCount = 0;
        using var configuration = host.CreateSettings("en");
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddBenchmark(configuration);
        services.AddHttpClient(BenchmarkApiClient.HttpClientName).AddHttpMessageHandler(() => new ReopenHandler(async cancellationToken =>
        {
            await host.StopAsync();
            await StartApiAsync(host, index, provider, cancellationToken, port, contextWindow);
            restartCount++;
        }));
        await using var owned = services.BuildServiceProvider();
        var runner = owned.GetRequiredService<BenchmarkRunService>();
        var runId = Guid.NewGuid();
        await runner.StartBenchmarkAsync(new(runId, "session-dialogue-v2", caseId, 1), token);
        var result = await runner.WaitForResultAsync(runId, token);
        Assert.AreEqual(BenchmarkRunState.Completed, result.Status.State, result.Status.Error?.ToString());
        Assert.IsNotNull(result.Dialogue);
        Assert.IsNotNull(result.Conversations);
        Assert.HasCount(2, result.Conversations);
        Assert.AreEqual(2, result.Dialogue.CorrectConversations);
        Assert.AreEqual(8, result.Dialogue.CorrectTurns);
        Assert.AreEqual(modelCalls * 3, provider.Requests.Count);
        Assert.AreEqual(modelCalls * 2, result.Dialogue.Usage.ObservedModelCalls);
        Assert.AreEqual(modelCalls * 2 * 60, result.Dialogue.Usage.ProviderTokens?.Total);
        Assert.IsNull(result.Dialogue.Usage.ProviderTokens?.CachedInput);
        Assert.IsNull(result.Dialogue.Usage.ProviderTokens?.ReasoningOutput);
        Assert.AreEqual(1, result.Dialogue.Usage.UsageCoverage);
        Assert.IsNotNull(result.Dialogue.Usage.EstimatedCosts?.Single());
        Assert.AreEqual(restarts, restartCount);
        Assert.IsTrue(provider.Requests.All(request => request.History.Length == 0));
        Assert.AreEqual(3, provider.Requests.Count(request => request.UserPrompt == fixture[0].Prompt
            && !request.SystemPrompt.Contains("Validated criteria for this history", StringComparison.Ordinal)));
        var stored = host.Sessions.List(null, null, 10, token).Items;
        Assert.HasCount(3, stored);
        if (caseId == "page-without-model")
        {
            Assert.AreEqual(4, result.Dialogue.Accuracy.Single(item => item.Metric == BenchmarkAccuracyMetric.NoModelCall).Correct);
            context.WriteLine(BenchmarkReport.ToMarkdown(result));
        }

        if (caseId == "history-isolation")
        {
            Assert.AreEqual(4, result.Dialogue.Accuracy.Single(item => item.Metric == BenchmarkAccuracyMetric.HistoryIsolation).Correct);
        }

        if (caseId == "context-retention")
        {
            Assert.AreEqual(4, result.Dialogue.Accuracy.Single(item => item.Metric == BenchmarkAccuracyMetric.ContextRetention).Correct);
            foreach (var summary in stored)
            {
                var session = host.Sessions.Get(summary.SessionId, token);
                var history = host.Sessions.GetEntries(summary.SessionId, session.MainHistoryId, null, 20, token);
                Assert.IsGreaterThan(contextWindow, history.Items.Sum(entry => Encoding.UTF8.GetByteCount(entry.Content)));
            }
        }
    }

    [TestMethod]
    public Task StatusReflectsCancellationCompletedDuringJournalRead() => ObserveLifecycleChangeAsync(resume: false);

    [TestMethod]
    public Task StatusReflectsResumeDuringJournalRead() => ObserveLifecycleChangeAsync(resume: true);

    [TestMethod]
    public async Task ResumesOnlyUnstartedWorkAndRejectsADifferentCatalogRevision()
    {
        var token = context.CancellationToken;
        var scenario = await new BenchmarkScenarioLoader().LoadAsync("clothing-search-v2", token);
        var fixture = scenario.Cases.Single(item => item.Id == "basic-shirt").Turns;
        Assert.IsNotNull(fixture);
        var seed = AdvancedClothingSeed.Generate(CatalogSeedProfile.Benchmark, token);
        using var index = CreateIndex(seed, fixture, 2);
        var inFlight = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var sent = 0;
        var provider = new SyntheticChat.Provider(async (request, cancellationToken) =>
        {
            if (Interlocked.Increment(ref sent) == 2)
            {
                inFlight.SetResult();
                await Task.Delay(TimeSpan.FromSeconds(30), cancellationToken);
            }

            return Reply(request, fixture);
        });
        await using var host = new LocalSessionApiFixture(SessionDataScope.Benchmark);
        await StartApiAsync(host, index, provider, token);
        using var configuration = host.CreateSettings("en");
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddBenchmark(configuration);
        await using var owned = services.BuildServiceProvider();
        var runner = owned.GetRequiredService<BenchmarkRunService>();
        var runId = Guid.NewGuid();
        await runner.StartBenchmarkAsync(new(runId, "clothing-search-v2", "basic-shirt", 1), token);
        await inFlight.Task.WaitAsync(TimeSpan.FromSeconds(15), token);
        await runner.CancelBenchmarkAsync(runId, token);
        var cancelled = await runner.WaitForResultAsync(runId, token);
        Assert.AreEqual(BenchmarkRunState.Cancelled, cancelled.Status.State);
        Assert.AreEqual(1, cancelled.Status.Counts.Cancelled);
        Assert.AreEqual(1, cancelled.Dialogue?.Usage.UncertainCalls);

        var journal = Path.Combine(host.Paths.BenchmarkDirectory, runId.ToString("N"), "cases.jsonl");
        await File.AppendAllTextAsync(journal, "{\"sequence\":", token);
        index.SequenceNumber = seed.Products.Count;
        var incompatible = await Assert.ThrowsAsync<BenchmarkRunException>(() => runner.ResumeBenchmarkAsync(runId, token));
        Assert.AreEqual(BenchmarkError.TargetChanged, incompatible.Error);
        Assert.HasCount(2, provider.Requests);

        index.SequenceNumber = seed.Products.Count - 1;
        await runner.ResumeBenchmarkAsync(runId, token);
        var resumed = await runner.WaitForResultAsync(runId, token);
        Assert.AreEqual(BenchmarkRunState.Completed, resumed.Status.State);
        Assert.AreEqual(1, resumed.Status.Counts.Cancelled);
        Assert.AreEqual(1, resumed.Status.Counts.Correct);
        Assert.HasCount(3, provider.Requests);
        var failures = await runner.GetFailedCasesAsync(runId, null, 0, 5, token);
        Assert.HasCount(1, failures.Cases);
        Assert.AreEqual(1, failures.Cases[0].Turns?.Single().Number);
    }

    [TestMethod]
    [DoNotParallelize]
    public async Task RunsCancelsAndResumesOverMcpWithAnIsolatedSyntheticApi()
    {
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(context.CancellationToken);
        lifetime.CancelAfter(TimeSpan.FromSeconds(45));
        var token = lifetime.Token;
        const string profileId = "clothing-search-v2";
        const string caseId = "basic-shirt";
        var scenario = await new BenchmarkScenarioLoader().LoadAsync(profileId, token);
        var fixture = scenario.Cases.Single(item => item.Id == caseId).Turns;
        Assert.IsNotNull(fixture);
        var seed = AdvancedClothingSeed.Generate(CatalogSeedProfile.Benchmark, token);
        using var index = CreateIndex(seed, fixture, 2);
        var inFlight = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        var provider = new SyntheticChat.Provider(async (request, cancellationToken) =>
        {
            if (Interlocked.Increment(ref calls) == 2)
            {
                inFlight.SetResult();
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            }

            return Reply(request, fixture);
        });
        await using var api = new LocalSessionApiFixture(SessionDataScope.Benchmark);
        await StartApiAsync(api, index, provider, token);
        var package = BenchmarkMcpTests.CopyHostForApi(api.Paths.RootPath, api.Address);
        var runId = Guid.NewGuid();
        var competingId = Guid.NewGuid();
        await using var owner = await BenchmarkMcpTests.OpenMcpAsync(api.Paths.RootPath, token, package, runId, profileId);
        await using var competitor = await BenchmarkMcpTests.OpenMcpAsync(api.Paths.RootPath, token, package, competingId, profileId);
        var start = new Dictionary<string, object?> { ["requestId"] = runId, ["profileId"] = profileId, ["caseId"] = caseId };
        var run = new Dictionary<string, object?> { ["runId"] = runId };
        BenchmarkMcpTests.RequireToolError(await owner.CallToolAsync("start_benchmark", new Dictionary<string, object?>(start)
        {
            ["profileId"] = "clothing-extraction"
        }, cancellationToken: token), "OperatorApprovalRequired");
        BenchmarkMcpTests.RequireToolError(await owner.CallToolAsync("start_benchmark", new Dictionary<string, object?>(start)
        {
            ["caseId"] = "unknown-case"
        }, cancellationToken: token), "InvalidRequest");

        var started = BenchmarkMcpTests.Read(await owner.CallToolAsync("start_benchmark", start, cancellationToken: token));
        Assert.AreEqual(runId, started.GetProperty("runId").GetGuid());
        Assert.AreEqual("starting", started.GetProperty("state").GetString());
        await inFlight.Task.WaitAsync(token);
        var repeated = BenchmarkMcpTests.Read(await owner.CallToolAsync("start_benchmark", start, cancellationToken: token));
        Assert.AreEqual(runId, repeated.GetProperty("runId").GetGuid());
        BenchmarkMcpTests.RequireToolError(await owner.CallToolAsync("start_benchmark", new Dictionary<string, object?>(start)
        {
            ["parallelism"] = 2
        }, cancellationToken: token), "RequestConflict");
        BenchmarkMcpTests.RequireToolError(await competitor.CallToolAsync("start_benchmark", new Dictionary<string, object?>(start)
        {
            ["requestId"] = competingId
        }, cancellationToken: token), "Busy");
        BenchmarkMcpTests.RequireToolError(await competitor.CallToolAsync("cancel_benchmark", run, cancellationToken: token), "NotLocalRun");
        BenchmarkMcpTests.RequireToolError(await competitor.CallToolAsync("resume_benchmark", run, cancellationToken: token), "OperatorApprovalRequired");
        Assert.HasCount(2, provider.Requests);

        var partial = BenchmarkMcpTests.Read(await owner.CallToolAsync("get_benchmark_results", run, cancellationToken: token));
        Assert.AreEqual("running", partial.GetProperty("status").GetProperty("state").GetString());
        var cancel = BenchmarkMcpTests.Read(await owner.CallToolAsync("cancel_benchmark", run, cancellationToken: token));
        Assert.AreEqual(runId, cancel.GetProperty("runId").GetGuid());
        Assert.IsTrue(cancel.GetProperty("state").GetString() is "cancelling" or "cancelled");
        var slot = Path.Combine(api.Paths.BenchmarkDirectory, "active.lock");
        var cancelled = await WaitForMcpFinalizationAsync(owner, run, "cancelled", slot, token);
        Assert.AreEqual(1, cancelled.GetProperty("counts").GetProperty("cancelled").GetInt32());

        index.SequenceNumber = seed.Products.Count;
        BenchmarkMcpTests.RequireToolError(await owner.CallToolAsync("resume_benchmark", run, cancellationToken: token), "TargetChanged");
        Assert.HasCount(2, provider.Requests);
        index.SequenceNumber = seed.Products.Count - 1;
        var resumed = BenchmarkMcpTests.Read(await owner.CallToolAsync("resume_benchmark", run, cancellationToken: token));
        Assert.AreEqual(runId, resumed.GetProperty("runId").GetGuid());
        var completed = await WaitForMcpFinalizationAsync(owner, run, "completed", slot, token);
        Assert.AreEqual(1, completed.GetProperty("counts").GetProperty("cancelled").GetInt32());
        Assert.AreEqual(1, completed.GetProperty("counts").GetProperty("correct").GetInt32());
        Assert.HasCount(3, provider.Requests);
        BenchmarkMcpTests.RequireToolError(await owner.CallToolAsync("resume_benchmark", run, cancellationToken: token), "RunNotResumable");

        await api.StopAsync();
        var unavailable = BenchmarkMcpTests.Read(await competitor.CallToolAsync("start_benchmark", new Dictionary<string, object?>(start)
        {
            ["requestId"] = competingId
        }, cancellationToken: token));
        Assert.AreEqual(competingId, unavailable.GetProperty("runId").GetGuid());
        var failed = await WaitForMcpFinalizationAsync(competitor, new Dictionary<string, object?> { ["runId"] = competingId },
            "failed", slot, token);
        Assert.AreEqual("targetUnavailable", failed.GetProperty("error").GetString());
        Assert.HasCount(3, provider.Requests);
    }

    private async Task ObserveLifecycleChangeAsync(bool resume)
    {
        var token = context.CancellationToken;
        var scenario = await new BenchmarkScenarioLoader().LoadAsync("clothing-search-v2", token);
        var fixture = scenario.Cases.Single(item => item.Id == "basic-shirt").Turns;
        Assert.IsNotNull(fixture);
        using var index = CreateIndex(AdvancedClothingSeed.Generate(CatalogSeedProfile.Benchmark, token), fixture, 2);
        var inFlight = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var resumedCase = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var finishResumedCase = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        var provider = new SyntheticChat.Provider(async (request, cancellationToken) =>
        {
            var call = Interlocked.Increment(ref calls);
            if (call == 2)
            {
                inFlight.SetResult();
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            }
            else if (call == 3)
            {
                resumedCase.SetResult();
                await finishResumedCase.Task.WaitAsync(cancellationToken);
            }

            return Reply(request, fixture);
        });
        await using var host = new LocalSessionApiFixture(SessionDataScope.Benchmark);
        await StartApiAsync(host, index, provider, token);
        using var configuration = host.CreateSettings("en");
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddBenchmark(configuration);
        var reading = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var pauseNextRead = 0;
        services.AddSingleton(new BenchmarkResultStore(new Lazy<LocalDataPaths>(() => host.Paths), async cancellationToken =>
        {
            if (Interlocked.Exchange(ref pauseNextRead, 0) == 1)
            {
                reading.SetResult();
                await release.Task.WaitAsync(cancellationToken);
            }
        }));
        await using var owned = services.BuildServiceProvider();
        var runner = owned.GetRequiredService<BenchmarkRunService>();
        var runId = Guid.NewGuid();
        await runner.StartBenchmarkAsync(new(runId, "clothing-search-v2", "basic-shirt", 1), token);
        try
        {
            await inFlight.Task.WaitAsync(TimeSpan.FromSeconds(15), token);
            Assert.AreEqual(BenchmarkRunState.Running, (await runner.GetStatusAsync(runId, token)).State);
            if (resume)
            {
                await runner.CancelBenchmarkAsync(runId, token);
                var cancelled = await runner.WaitForResultAsync(runId, token);
                Assert.AreEqual(BenchmarkRunState.Cancelled, cancelled.Status.State);
                Assert.AreEqual(0, cancelled.Status.Counts.Uncertain);
            }

            Interlocked.Exchange(ref pauseNextRead, 1);
            var pending = runner.GetStatusAsync(runId, token);
            BenchmarkRunStatusDto observed;
            try
            {
                await reading.Task.WaitAsync(TimeSpan.FromSeconds(15), token);
                if (resume)
                {
                    await runner.ResumeBenchmarkAsync(runId, token);
                    await resumedCase.Task.WaitAsync(TimeSpan.FromSeconds(15), token);
                }
                else
                {
                    var cancellation = await runner.CancelBenchmarkAsync(runId, token);
                    Assert.IsTrue(cancellation.State is BenchmarkRunState.Cancelling or BenchmarkRunState.Cancelled);
                    await runner.WaitForResultAsync(runId, token);
                }
            }
            finally
            {
                release.SetResult();
                observed = await pending;
            }

            Assert.AreEqual(resume ? BenchmarkRunState.Running : BenchmarkRunState.Cancelled, observed.State);
            Assert.AreEqual(0, observed.Counts.Uncertain);
            Assert.AreEqual(1, observed.Counts.Cancelled);
            Assert.AreEqual((await runner.GetStatusAsync(runId, token)).Counts, observed.Counts);
            if (resume)
            {
                finishResumedCase.SetResult();
                var result = await runner.WaitForResultAsync(runId, token);
                Assert.AreEqual(BenchmarkRunState.Completed, result.Status.State);
                Assert.AreEqual(1, result.Status.Counts.Correct);
            }
        }
        finally
        {
            await ((IHostedService)runner).StopAsync(token);
        }
    }

    private static async Task<JsonElement> WaitForMcpFinalizationAsync(McpClient client, Dictionary<string, object?> run,
        string state, string slot, CancellationToken token)
    {
        while (true)
        {
            var status = BenchmarkMcpTests.Read(await client.CallToolAsync("get_benchmark_status", run, cancellationToken: token));
            var observed = status.GetProperty("state").GetString();
            if (observed is "starting" or "running" or "cancelling")
            {
                if (state == "cancelled")
                {
                    Assert.AreEqual("cancelling", observed, "The run returned to an earlier state after cancellation.");
                }
            }
            else
            {
                Assert.AreEqual(state, observed, $"Unexpected terminal status: {status}");
                if (IsSlotReleased(slot))
                {
                    return status;
                }
            }

            await Task.Delay(TimeSpan.FromMilliseconds(50), token);
        }
    }

    private static bool IsSlotReleased(string path)
    {
        try
        {
            // The final snapshot becomes visible before the run releases its global lease.
            using var observer = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return observer.CanRead;
        }
        catch (IOException exception) when (LocalDataAccess.IsSharingViolation(exception))
        {
            return false;
        }
    }

    private static Task StartApiAsync(LocalSessionApiFixture host, SyntheticClothingIndex index, SyntheticChat.Provider provider,
        CancellationToken token, int port = 0, int contextWindow = ContextWindow)
    {
        var model = SyntheticChat.Model(contextWindow: contextWindow);
        var runtime = new ChatRuntimeRevisionDto(ClothingSearchModule.ModuleId, model.ConnectionId, model.Provider, model.ModelId, false, null, 5, 5)
        {
            CatalogIndexName = SeedGenerator.BenchmarkIndexName,
            BenchmarkPolicy = new(ClothingSearchModule.ContextPolicyRevision, contextWindow, contextWindow - 5, 5, model.Tariff?.Revision, null)
        };
        var search = AdvancedClothingQueryTests.OpenSearch(index, SeedGenerator.BenchmarkIndexName);
        return host.StartAsync(token, scope: SessionDataScope.Benchmark, model: model, port: port,
            createModule: services => StatefulClothingSearchTests.CreateModule(services.GetRequiredService<SessionService>(), search, provider,
                services.GetRequiredService<LlmCallExecutor>(), runtime));
    }

    [TestMethod]
    public async Task BenchmarkClientCannotAccessAnInteractiveSessionEvenWithEqualKeyBytes()
    {
        var token = context.CancellationToken;
        await using var host = new LocalSessionApiFixture();
        host.ReuseInteractiveKeyForBenchmark();
        var provider = new SyntheticChat.Provider();
        await host.StartAsync(token, provider);
        var session = host.Sessions.Create(new CreateSessionRequestDto(Guid.NewGuid(), "Interactive"), "Interactive", token).Detail;
        using var configuration = host.CreateSettings("en");
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddBenchmark(configuration);
        await using var owned = services.BuildServiceProvider();
        var client = owned.GetRequiredService<BenchmarkApiClient>();
        var denied = await Assert.ThrowsAsync<BenchmarkRunException>(() => client.ReopenSessionAsync(session.Session.SessionId, 5, token));
        Assert.AreEqual(BenchmarkError.TargetUnavailable, denied.Error);
        Assert.IsEmpty(provider.Requests);
    }

    private static SyntheticClothingIndex CreateIndex(AdvancedClothingSeed seed, BenchmarkDialogueTurnDto[] fixture, int repetitions)
    {
        var pages = fixture.Select(turn => turn.Expected).Where(item => item.Criteria is not null).ToArray();
        var queue = new Queue<BenchmarkSearchExpectationDto>(Enumerable.Range(0, repetitions).SelectMany(_ => pages));
        return new SyntheticClothingIndex(SeedGenerator.BenchmarkIndexName)
        {
            SequenceNumber = seed.Products.Count - 1,
            Mapping = JsonSerializer.SerializeToElement(new { _meta = new { catalog_revision = seed.Revision } }),
            SearchReply = query =>
            {
                var page = queue.Dequeue();
                Assert.AreEqual(page.Offset, query.GetProperty("from").GetInt32());
                var criteria = page.Criteria ?? throw new InvalidOperationException("Missing synthetic query criteria.");
                var matches = BenchmarkFixtureTests.Search(seed.Products, criteria);
                return AdvancedClothingQueryTests.PageResponse(matches.Length, matches.Skip(page.Offset).Take(10).ToArray(), SeedGenerator.BenchmarkIndexName);
            }
        };
    }

    private static LlmResponseDto Reply(LlmRequestDto request, BenchmarkDialogueTurnDto[] fixture)
    {
        var step = Array.FindIndex(fixture, turn => turn.Prompt == request.UserPrompt);
        Assert.IsTrue(step >= 0);
        var turn = fixture[step];
        Assert.IsFalse(turn.IsPageRequest);
        var expected = turn.Expected.Criteria ?? throw new InvalidOperationException("Missing synthetic extraction criteria.");
        var earlier = step == 0 ? null : fixture[step - 1].Expected.Criteria;
        if (turn.History == BenchmarkHistoryAction.Main)
        {
            earlier = fixture[0].Expected.Criteria;
        }

        var conditions = expected.Conditions.Except(earlier?.Conditions ?? [], ConditionEquality.Instance).ToArray();
        var edits = conditions.Select(condition => new { operation = "set", evidence = turn.Prompt, condition }).ToArray();
        var sort = expected.Sort != (earlier?.Sort ?? ClothingSearchSort.Relevance) ? expected.Sort : (ClothingSearchSort?)null;
        var body = new
        {
            intent = "productSearch",
            edits,
            sort,
            sortEvidence = sort is null ? null : turn.Prompt,
            allProducts = step == 0 && expected.Conditions.Length == 0,
            resetEvidence = step == 0 && expected.Conditions.Length == 0 ? turn.Prompt : null
        };
        return StatefulClothingSearchTests.Reply(JsonSerializer.Serialize(body, ModelJson));
    }

    private sealed class ConditionEquality : IEqualityComparer<ClothingSearchConditionDto>
    {
        public static ConditionEquality Instance { get; } = new();
        public bool Equals(ClothingSearchConditionDto? left, ClothingSearchConditionDto? right) => left is not null && right is not null
            && (left with { Values = null }) == (right with { Values = null }) && (left.Values ?? []).SequenceEqual(right.Values ?? []);
        public int GetHashCode(ClothingSearchConditionDto value) => (value with { Values = null }).GetHashCode();
    }

    private sealed class ReopenHandler(Func<CancellationToken, Task> restart) : DelegatingHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.Method == HttpMethod.Get && request.RequestUri?.AbsolutePath is { } path
                && path.StartsWith(ApiEndpoints.Sessions + "/", StringComparison.Ordinal) && Guid.TryParse(path.AsSpan(ApiEndpoints.Sessions.Length + 1), out var sessionId)
                && sessionId != Guid.Empty)
            {
                await restart(cancellationToken);
            }

            return await base.SendAsync(request, cancellationToken);
        }
    }
}
