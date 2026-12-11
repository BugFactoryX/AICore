namespace AICore.Tests.Benchmark;

[TestClass]
public sealed class BenchmarkMcpTests(TestContext context)
{
    [TestMethod]
    public async Task DiscoversAndExercisesAllNineStdioToolsWithoutAuthorizingExecution()
    {
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(context.CancellationToken);
        lifetime.CancelAfter(TimeSpan.FromSeconds(35));
        var token = lifetime.Token;
        using var data = new PrivateSessionTestData();
        var runId = await StoreReportAsync(data.Paths, token);
        var candidateId = await StoreReportAsync(data.Paths, token, candidate: true);
        var executable = typeof(BenchmarkTools).Assembly.Location;
        var runtime = Environment.GetEnvironmentVariable("DOTNET_ROOT_X64") ?? Environment.GetEnvironmentVariable("DOTNET_ROOT")
            ?? Path.GetDirectoryName(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH"));
        var transport = new StdioClientTransport(new StdioClientTransportOptions
        {
            Command = "dotnet",
            Arguments = [executable],
            WorkingDirectory = AppContext.BaseDirectory,
            InheritEnvironmentVariables = false,
            EnvironmentVariables = new Dictionary<string, string?>
            {
                ["SystemRoot"] = Environment.GetEnvironmentVariable("SystemRoot"),
                ["PATH"] = runtime ?? Environment.GetEnvironmentVariable("PATH"),
                ["DOTNET_ROOT"] = Environment.GetEnvironmentVariable("DOTNET_ROOT"),
                ["DOTNET_ROOT_X64"] = Environment.GetEnvironmentVariable("DOTNET_ROOT_X64"),
                ["LocalData__RootPath"] = data.Paths.RootPath
            }
        });
        await using var mcp = await McpClient.CreateAsync(transport, cancellationToken: token);
        var tools = await mcp.ListToolsAsync(cancellationToken: token);
        CollectionAssert.AreEquivalent(new[] { "list_benchmarks", "start_benchmark", "get_benchmark_status", "get_benchmark_results",
            "cancel_benchmark", "resume_benchmark", "get_test_case", "get_failed_cases", "compare_benchmarks" }, tools.Select(tool => tool.Name).ToArray());

        var list = Read(await mcp.CallToolAsync("list_benchmarks", cancellationToken: token));
        var profiles = list.GetProperty("profiles").EnumerateArray().ToArray();
        Assert.HasCount(4, profiles);
        var dialogue = profiles.Single(profile => profile.GetProperty("id").GetString() == "session-dialogue-v2");
        Assert.AreEqual(90, dialogue.GetProperty("plan").GetProperty("measuredModelCalls").GetInt32());
        var testCase = Read(await mcp.CallToolAsync("get_test_case", new Dictionary<string, object?>
        {
            ["datasetId"] = "session-dialogue.hu.v2", ["caseId"] = "history-isolation"
        }, cancellationToken: token));
        Assert.AreEqual(4, testCase.GetProperty("turns").GetArrayLength());

        var run = new Dictionary<string, object?> { ["runId"] = runId };
        var status = Read(await mcp.CallToolAsync("get_benchmark_status", run, cancellationToken: token));
        Assert.AreEqual("completed", status.GetProperty("state").GetString());
        var results = Read(await mcp.CallToolAsync("get_benchmark_results", run, cancellationToken: token));
        Assert.AreEqual(1, results.GetProperty("dialogue").GetProperty("observedTurns").GetInt32());
        var failed = Read(await mcp.CallToolAsync("get_failed_cases", run, cancellationToken: token));
        var turn = failed.GetProperty("cases")[0].GetProperty("turns")[0];
        Assert.AreEqual(1, turn.GetProperty("number").GetInt32());
        Assert.AreEqual("price", turn.GetProperty("evaluation").GetProperty("differences")[0].GetProperty("field").GetString());
        var comparison = Read(await mcp.CallToolAsync("compare_benchmarks", new Dictionary<string, object?>
        {
            ["baselineRunId"] = runId, ["candidateRunId"] = runId
        }, cancellationToken: token));
        Assert.AreEqual("comparable", comparison.GetProperty("comparability").GetString());
        var qualified = Read(await mcp.CallToolAsync("compare_benchmarks", new Dictionary<string, object?>
        {
            ["baselineRunId"] = runId, ["candidateRunId"] = candidateId
        }, cancellationToken: token));
        Assert.AreEqual("qualified", qualified.GetProperty("comparability").GetString());
        Assert.AreEqual("other-model", qualified.GetProperty("candidateTarget").GetProperty("modelId").GetString());
        CollectionAssert.AreEquivalent(new[] { "modelOrConnectionChanged", "contextPolicyChanged", "pricingRevisionChanged" },
            qualified.GetProperty("conditions").EnumerateArray().Select(item => item.GetString()).ToArray());
        Assert.AreEqual("completed", Read(await mcp.CallToolAsync("cancel_benchmark", run, cancellationToken: token)).GetProperty("state").GetString());

        var requestId = Guid.NewGuid();
        RequireApproval(await mcp.CallToolAsync("start_benchmark", new Dictionary<string, object?>
        {
            ["profileId"] = "clothing-search-v2", ["requestId"] = requestId
        }, cancellationToken: token));
        RequireApproval(await mcp.CallToolAsync("resume_benchmark", run, cancellationToken: token));
        Assert.IsFalse(Directory.Exists(Path.Combine(data.Paths.BenchmarkDirectory, requestId.ToString("N"))));
    }

    private static JsonElement Read(CallToolResult result)
    {
        Assert.AreNotEqual(true, result.IsError, ToolText(result));
        Assert.IsNotNull(result.StructuredContent);
        return result.StructuredContent.Value;
    }

    private static void RequireApproval(CallToolResult result)
    {
        Assert.AreEqual(true, result.IsError);
        StringAssert.Contains(ToolText(result), "OperatorApprovalRequired");
    }

    private static string ToolText(CallToolResult result) => string.Join(" ", result.Content.OfType<TextContentBlock>().Select(block => block.Text));

    private static async Task<Guid> StoreReportAsync(LocalDataPaths paths, CancellationToken token, bool candidate = false)
    {
        var scenario = await new BenchmarkScenarioLoader().LoadAsync("clothing-search-v2", token);
        Assert.IsNotNull(scenario.Catalog);
        var runId = Guid.NewGuid();
        var catalog = scenario.Catalog;
        var model = candidate ? "other-model" : "test-model";
        var connection = candidate ? "other-connection" : "test";
        var window = candidate ? 4_096 : 8_192;
        var tariff = candidate ? "other-tariff" : "test-pricing-v1";
        var target = new ActiveModuleDto(ClothingSearchModule.ModuleId, "Synthetic", model)
        {
            RuntimeRevision = new ChatRuntimeRevisionDto(ClothingSearchModule.ModuleId, connection, "Synthetic", model, false, null, 5, 5)
            {
                PromptSha256 = new string('A', 64), Catalog = new ClothingCatalogRevisionDto("synthetic-index", catalog.MaximumSequenceNumber),
                CatalogIndexName = catalog.IndexName, CatalogSeedFingerprint = catalog.SeedFingerprint,
                BenchmarkPolicy = new(ClothingSearchModule.ContextPolicyRevision, window, window - 5, 5, tariff, null)
            }
        };
        var plan = new BenchmarkPlanDto(catalog, AdvancedClothingEvaluator.Revision, 1, 1, 0, 0, 1);
        var run = new BenchmarkRunSnapshot(new(runId, "clothing-search-v2", "price-cap", 1), scenario.Fingerprint, DateTimeOffset.UtcNow,
            1, BenchmarkRunState.Completed, target, 1, EvaluatorRevision: plan.EvaluatorRevision, Plan: plan);
        var store = new BenchmarkResultStore(paths);
        using var slot = store.AcquireSlot();
        using var lease = store.AcquireRun(runId);
        var start = new BenchmarkCaseCheckpoint(0, "price-cap", 1, false);
        await store.AppendAsync(runId, start, token);
        var evidence = new BenchmarkTurnEvaluationDto(true, NumericRange: false)
        {
            Differences = [new BenchmarkConditionDifferenceDto(ClothingSearchField.Price, ExtractionConditionKind.Required)]
        };
        await store.AppendAsync(runId, start with
        {
            Outcome = BenchmarkOutcome.Succeeded, Score = BenchmarkScore.Incorrect,
            Turns = [new BenchmarkTurnResultDto(1, BenchmarkOutcome.Succeeded, 10, false, evidence, null, target.RuntimeRevision.PromptSha256)]
        }, token);
        await store.PublishRunAsync(run, token);
        return runId;
    }
}
