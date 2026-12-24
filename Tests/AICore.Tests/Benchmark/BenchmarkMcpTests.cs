namespace AICore.Tests.Benchmark;

[TestClass]
// A cold stdio host must complete discovery within its deadline even on a busy test machine.
[DoNotParallelize]
public sealed class BenchmarkMcpTests(TestContext context)
{
    private const string TestHostDirectory = "McpTestHost";
    private const string TestHostAssembly = "AICore.MCP.dll";

    [TestMethod]
    public async Task DiscoversAndExercisesAllNineStdioToolsWithoutAuthorizingExecution()
    {
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(context.CancellationToken);
        lifetime.CancelAfter(TimeSpan.FromSeconds(35));
        var token = lifetime.Token;
        using var data = new PrivateSessionTestData();
        var runId = await StoreReportAsync(data.Paths, token);
        var candidateId = await StoreReportAsync(data.Paths, token, candidate: true);
        var files = CaptureFiles(data.Paths.BenchmarkDirectory);
        await using var mcp = await OpenMcpAsync(data.Paths.RootPath, token);
        Assert.AreEqual("aicore_benchmark", mcp.ServerInfo?.Name);
        var tools = await mcp.ListToolsAsync(cancellationToken: token);
        CollectionAssert.AreEquivalent(new[] { "list_benchmarks", "start_benchmark", "get_benchmark_status", "get_benchmark_results",
            "cancel_benchmark", "resume_benchmark", "get_test_case", "get_failed_cases", "compare_benchmarks" }, tools.Select(tool => tool.Name).ToArray());
        foreach (var tool in tools)
        {
            Assert.IsFalse(string.IsNullOrWhiteSpace(tool.Description), tool.Name);
            Assert.AreEqual("object", tool.JsonSchema.GetProperty("type").GetString(), tool.Name);
            Assert.AreEqual("object", tool.ReturnJsonSchema?.GetProperty("type").GetString(), tool.Name);
            string[] required = tool.Name switch
            {
                "list_benchmarks" => [],
                "start_benchmark" => ["profileId", "requestId"],
                "get_test_case" => ["datasetId", "caseId"],
                "compare_benchmarks" => ["baselineRunId", "candidateRunId"],
                _ => ["runId"]
            };
            var schemaRequired = tool.JsonSchema.TryGetProperty("required", out var parameters)
                ? parameters.EnumerateArray().Select(parameter => parameter.GetString()).ToArray()
                : [];
            CollectionAssert.AreEquivalent(required, schemaRequired, tool.Name);
            var modifiesRun = tool.Name is "start_benchmark" or "cancel_benchmark" or "resume_benchmark";
            Assert.AreEqual(!modifiesRun, tool.ProtocolTool.Annotations?.ReadOnlyHint ?? false, tool.Name);
            Assert.AreEqual(modifiesRun, tool.ProtocolTool.Annotations?.OpenWorldHint, tool.Name);
            Assert.IsFalse(tool.JsonSchema.GetProperty("properties").TryGetProperty("cancellationToken", out _), tool.Name);
        }

        var list = Read(await mcp.CallToolAsync("list_benchmarks", cancellationToken: token));
        var profiles = list.GetProperty("profiles").EnumerateArray().ToArray();
        CollectionAssert.AreEquivalent(new[] { "clothing-extraction", "clothing-search-v2", "session-dialogue-v2" },
            profiles.Select(profile => profile.GetProperty("id").GetString()).ToArray());
        var search = profiles.Single(profile => profile.GetProperty("id").GetString() == "clothing-search-v2");
        Assert.AreEqual(80, search.GetProperty("plan").GetProperty("measuredModelCalls").GetInt32());
        Assert.AreEqual(1, search.GetProperty("plan").GetProperty("warmupModelCalls").GetInt32());
        var dialogue = profiles.Single(profile => profile.GetProperty("id").GetString() == "session-dialogue-v2");
        Assert.AreEqual(90, dialogue.GetProperty("plan").GetProperty("measuredModelCalls").GetInt32());
        Assert.AreEqual(4, dialogue.GetProperty("plan").GetProperty("warmupModelCalls").GetInt32());
        var testCase = Read(await mcp.CallToolAsync("get_test_case", new Dictionary<string, object?>
        {
            ["datasetId"] = "session-dialogue.hu.v2",
            ["caseId"] = "history-isolation"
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
        var nextPage = Read(await mcp.CallToolAsync("get_failed_cases", new Dictionary<string, object?>
        {
            ["runId"] = runId,
            ["caseId"] = "price-cap",
            ["offset"] = 1,
            ["limit"] = 1
        }, cancellationToken: token));
        Assert.AreEqual(0, nextPage.GetProperty("cases").GetArrayLength());
        var comparison = Read(await mcp.CallToolAsync("compare_benchmarks", new Dictionary<string, object?>
        {
            ["baselineRunId"] = runId,
            ["candidateRunId"] = runId
        }, cancellationToken: token));
        Assert.AreEqual("comparable", comparison.GetProperty("comparability").GetString());
        var qualified = Read(await mcp.CallToolAsync("compare_benchmarks", new Dictionary<string, object?>
        {
            ["baselineRunId"] = runId,
            ["candidateRunId"] = candidateId
        }, cancellationToken: token));
        Assert.AreEqual("qualified", qualified.GetProperty("comparability").GetString());
        Assert.AreEqual("other-model", qualified.GetProperty("candidateTarget").GetProperty("modelId").GetString());
        CollectionAssert.AreEquivalent(new[] { "modelOrConnectionChanged", "contextPolicyChanged", "pricingRevisionChanged" },
            qualified.GetProperty("conditions").EnumerateArray().Select(item => item.GetString()).ToArray());
        CollectionAssert.AreEquivalent(files, CaptureFiles(data.Paths.BenchmarkDirectory));
        Assert.AreEqual("completed", Read(await mcp.CallToolAsync("cancel_benchmark", run, cancellationToken: token)).GetProperty("state").GetString());

        var requestId = Guid.NewGuid();
        RequireToolError(await mcp.CallToolAsync("start_benchmark", new Dictionary<string, object?>
        {
            ["profileId"] = "clothing-search-v2",
            ["requestId"] = requestId
        }, cancellationToken: token), "OperatorApprovalRequired");
        RequireToolError(await mcp.CallToolAsync("resume_benchmark", run, cancellationToken: token), "OperatorApprovalRequired");
        Assert.IsFalse(Directory.Exists(Path.Combine(data.Paths.BenchmarkDirectory, requestId.ToString("N"))));
        CollectionAssert.AreEquivalent(files, CaptureFiles(data.Paths.BenchmarkDirectory));
    }

    [TestMethod]
    public async Task StartsWithoutLocalDataAndChecksTheRootBeforeAnyRunAccess()
    {
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(context.CancellationToken);
        lifetime.CancelAfter(TimeSpan.FromSeconds(25));
        var token = lifetime.Token;
        using var data = new PrivateSessionTestData();
        var root = Path.Combine(data.Paths.RootPath, "missing-root");
        var runId = Guid.NewGuid();
        const string profileId = "clothing-extraction";
        await using var mcp = await OpenMcpAsync(root, token, approvedRunId: runId, approvedProfile: profileId);
        Assert.HasCount(9, await mcp.ListToolsAsync(cancellationToken: token));
        Assert.AreEqual(3, Read(await mcp.CallToolAsync("list_benchmarks", cancellationToken: token)).GetProperty("profiles").GetArrayLength());
        var fixture = Read(await mcp.CallToolAsync("get_test_case", new Dictionary<string, object?>
        {
            ["datasetId"] = "session-dialogue.hu.v2",
            ["caseId"] = "history-isolation"
        }, cancellationToken: token));
        Assert.AreEqual(4, fixture.GetProperty("turns").GetArrayLength());

        var run = new Dictionary<string, object?> { ["runId"] = runId };
        RequireToolError(await mcp.CallToolAsync("get_benchmark_status", run, cancellationToken: token), "StorageFailure");
        RequireToolError(await mcp.CallToolAsync("resume_benchmark", run, cancellationToken: token), "StorageFailure");
        RequireToolError(await mcp.CallToolAsync("start_benchmark", new Dictionary<string, object?>
        {
            ["profileId"] = profileId,
            ["requestId"] = runId
        }, cancellationToken: token), "StorageFailure");
        Assert.IsFalse(Directory.Exists(root));

        if (OperatingSystem.IsWindows())
        {
            Directory.CreateDirectory(root);
        }
        else
        {
            Directory.CreateDirectory(root, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        RequireToolError(await mcp.CallToolAsync("get_benchmark_status", run, cancellationToken: token), "RunNotFound");
        Assert.IsFalse(Directory.Exists(Path.Combine(root, "Benchmark")));
    }

    [TestMethod]
    public async Task RejectsMissingAndInvalidToolInputsAndUnknownIdentifiers()
    {
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(context.CancellationToken);
        lifetime.CancelAfter(TimeSpan.FromSeconds(25));
        var token = lifetime.Token;
        using var data = new PrivateSessionTestData();
        var runId = Guid.NewGuid();
        const string unknownProfile = "unknown-profile";
        await using var mcp = await OpenMcpAsync(data.Paths.RootPath, token, approvedRunId: runId, approvedProfile: unknownProfile);
        var tools = await mcp.ListToolsAsync(cancellationToken: token);
        foreach (var tool in tools.Where(tool => tool.JsonSchema.TryGetProperty("required", out var required) && required.GetArrayLength() > 0))
        {
            Assert.AreEqual(true, (await mcp.CallToolAsync(tool.Name, cancellationToken: token)).IsError, tool.Name);
        }

        var run = new Dictionary<string, object?> { ["runId"] = runId };
        var runTools = new[] { "get_benchmark_status", "get_benchmark_results", "get_failed_cases", "cancel_benchmark", "resume_benchmark" };
        var lookups = await Task.WhenAll(runTools.Select(name => mcp.CallToolAsync(name, run, cancellationToken: token).AsTask()));
        foreach (var lookup in lookups)
        {
            RequireToolError(lookup, "RunNotFound");
        }

        var invalidRun = new Dictionary<string, object?> { ["runId"] = "not-a-uuid" };
        foreach (var name in runTools)
        {
            Assert.AreEqual(true, (await mcp.CallToolAsync(name, invalidRun, cancellationToken: token)).IsError, name);
        }

        RequireToolError(await mcp.CallToolAsync("get_failed_cases", new Dictionary<string, object?>
        {
            ["runId"] = runId,
            ["offset"] = -1
        }, cancellationToken: token), "InvalidRequest");
        RequireToolError(await mcp.CallToolAsync("compare_benchmarks", new Dictionary<string, object?>
        {
            ["baselineRunId"] = runId,
            ["candidateRunId"] = Guid.NewGuid()
        }, cancellationToken: token), "RunNotFound");
        RequireToolError(await mcp.CallToolAsync("get_test_case", new Dictionary<string, object?>
        {
            ["datasetId"] = "session-dialogue.hu.v2",
            ["caseId"] = "unknown-case"
        }, cancellationToken: token), "InvalidRequest");
        RequireToolError(await mcp.CallToolAsync("start_benchmark", new Dictionary<string, object?>
        {
            ["profileId"] = unknownProfile,
            ["requestId"] = runId
        }, cancellationToken: token), "InvalidProfile");
        Assert.IsFalse(Directory.Exists(Path.Combine(data.Paths.BenchmarkDirectory, runId.ToString("N"))));
    }

    [TestMethod]
    public async Task ReadsDurableResultsAndRejectsInsecureOrCorruptCheckpoints()
    {
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(context.CancellationToken);
        lifetime.CancelAfter(TimeSpan.FromSeconds(25));
        var token = lifetime.Token;
        using var data = new PrivateSessionTestData();
        var runId = await StoreReportAsync(data.Paths, token);
        var directory = Path.Combine(data.Paths.BenchmarkDirectory, runId.ToString("N"));
        var run = new Dictionary<string, object?> { ["runId"] = runId };
        await using var mcp = await OpenMcpAsync(data.Paths.RootPath, token);

        var summary = Path.Combine(directory, "published", "summary.json");
        Assert.IsTrue(File.Exists(summary));
        File.Delete(summary);
        var results = Read(await mcp.CallToolAsync("get_benchmark_results", run, cancellationToken: token));
        Assert.AreEqual(1, results.GetProperty("dialogue").GetProperty("observedTurns").GetInt32());
        Assert.IsFalse(File.Exists(summary));

        var journal = new FileInfo(Path.Combine(directory, "cases.jsonl"));
        if (OperatingSystem.IsWindows())
        {
            var access = journal.GetAccessControl();
            var everyone = new SecurityIdentifier(WellKnownSidType.WorldSid, null);
            var rule = new FileSystemAccessRule(everyone, FileSystemRights.Read, AccessControlType.Allow);
            access.AddAccessRule(rule);
            journal.SetAccessControl(access);
            try
            {
                RequireToolError(await mcp.CallToolAsync("get_benchmark_results", run, cancellationToken: token), "StorageFailure");
            }
            finally
            {
                access.RemoveAccessRuleSpecific(rule);
                journal.SetAccessControl(access);
            }
        }
        else
        {
            var privateMode = File.GetUnixFileMode(journal.FullName);
            File.SetUnixFileMode(journal.FullName, privateMode | UnixFileMode.OtherRead);
            try
            {
                RequireToolError(await mcp.CallToolAsync("get_benchmark_results", run, cancellationToken: token), "StorageFailure");
            }
            finally
            {
                File.SetUnixFileMode(journal.FullName, privateMode);
            }
        }

        await File.AppendAllTextAsync(journal.FullName, "invalid-checkpoint\n", token);
        RequireToolError(await mcp.CallToolAsync("get_benchmark_results", run, cancellationToken: token), "StorageFailure");
    }

    internal static Task<McpClient> OpenMcpAsync(string dataRoot, CancellationToken token, string? hostDirectory = null,
        Guid? approvedRunId = null, string? approvedProfile = null)
    {
        var directory = hostDirectory ?? Path.Combine(AppContext.BaseDirectory, TestHostDirectory);
        var executable = Path.Combine(directory, TestHostAssembly);
        Assert.IsTrue(File.Exists(executable), $"The MCP test host was not published to {directory}.");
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
                ["LocalData__RootPath"] = dataRoot,
                ["AICORE_MCP_APPROVED_RUN_ID"] = approvedRunId?.ToString("D"),
                ["AICORE_MCP_APPROVED_PROFILE"] = approvedProfile
            }
        });
        return McpClient.CreateAsync(transport, cancellationToken: token);
    }

    internal static string CopyHostForApi(string tempRoot, Uri apiAddress)
    {
        var source = Path.Combine(AppContext.BaseDirectory, TestHostDirectory);
        var destination = Path.Combine(tempRoot, TestHostDirectory);
        foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
        {
            var target = Path.Combine(destination, Path.GetRelativePath(source, file));
            Directory.CreateDirectory(Path.GetDirectoryName(target) ?? throw new InvalidOperationException("Missing test host directory."));
            File.Copy(file, target);
        }

        var settings = Path.Combine(destination, "Configurations", "appsettings.json");
        var appSettings = JsonNode.Parse(File.ReadAllText(settings));
        Assert.IsNotNull(appSettings);
        var api = appSettings[ApiOptions.SectionName] ??= new JsonObject();
        api[nameof(ApiOptions.BaseUrl)] = apiAddress.AbsoluteUri;
        File.WriteAllText(settings, appSettings.ToJsonString());
        return destination;
    }

    internal static JsonElement Read(CallToolResult result)
    {
        Assert.AreNotEqual(true, result.IsError, ToolText(result));
        Assert.IsNotNull(result.StructuredContent);
        return result.StructuredContent.Value;
    }

    internal static void RequireToolError(CallToolResult result, string code)
    {
        Assert.AreEqual(true, result.IsError);
        StringAssert.Contains(ToolText(result), code);
    }

    private static string ToolText(CallToolResult result) => string.Join(" ", result.Content.OfType<TextContentBlock>().Select(block => block.Text));

    private static string[] CaptureFiles(string root) => Directory.GetFiles(root, "*", SearchOption.AllDirectories)
        .Select(path => $"{path} {Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)))}").ToArray();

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
                PromptSha256 = new string('A', 64),
                Catalog = new ClothingCatalogRevisionDto("synthetic-index", catalog.MaximumSequenceNumber),
                CatalogIndexName = catalog.IndexName,
                CatalogSeedFingerprint = catalog.SeedFingerprint,
                BenchmarkPolicy = new(ClothingSearchModule.ContextPolicyRevision, window, window - 5, 5, tariff, null)
            }
        };
        var plan = new BenchmarkPlanDto(catalog, AdvancedClothingEvaluator.Revision, 1, 1, 0, 0, 1);
        var run = new BenchmarkRunSnapshot(new(runId, "clothing-search-v2", "price-cap", 1), scenario.Fingerprint, DateTimeOffset.UtcNow,
            1, BenchmarkRunState.Completed, target, 1, EvaluatorRevision: plan.EvaluatorRevision, Plan: plan);
        var store = new BenchmarkResultStore(new Lazy<LocalDataPaths>(() => paths));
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
            Outcome = BenchmarkOutcome.Succeeded,
            Score = BenchmarkScore.Incorrect,
            Turns = [new BenchmarkTurnResultDto(1, BenchmarkOutcome.Succeeded, 10, false, evidence, null, target.RuntimeRevision.PromptSha256)]
        }, token);
        await store.PublishRunAsync(run, token);
        return runId;
    }
}
