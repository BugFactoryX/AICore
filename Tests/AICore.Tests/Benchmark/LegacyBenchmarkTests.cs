namespace AICore.Tests.Benchmark;

[TestClass]
public sealed class LegacyBenchmarkTests(TestContext context)
{
    [TestMethod]
    public async Task LostChatResponseIsUncertainAndDoesNotTriggerAnotherAttempt()
    {
        var token = context.CancellationToken;
        var runtime = new ChatRuntimeRevisionDto(ClothingSearchModule.ModuleId, "test", "Synthetic", "test-model", false, null, null, 5)
        {
            PromptSha256 = new string('A', 64),
            Catalog = new ClothingCatalogRevisionDto("synthetic-catalog", 4),
            CatalogIndexName = SeedGenerator.ClothingIndexName
        };
        const string profileId = "clothing-extraction";
        const string caseId = "exact-shirt";
        var scenario = await new BenchmarkScenarioLoader().LoadAsync(profileId, token);
        var testCase = scenario.Cases.Single(item => item.Id == caseId);
        Assert.IsNotNull(testCase.ExpectedExtraction);
        var target = new SyntheticLegacyTarget(new ActiveModuleDto(runtime.ModuleId, runtime.Provider, runtime.ModelId) { RuntimeRevision = runtime },
            testCase.Prompt, new ExtractionResponseDto(ExtractionResponseDto.CurrentVersion, testCase.ExpectedExtraction.Conditions,
                testCase.ExpectedExtraction.MatchedIds, []));
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(server => server.Listen(IPAddress.Loopback, 0));
        builder.Services.AddSingleton(target);
        builder.Services.AddSignalR();
        await using var app = builder.Build();
        app.MapGet(ApiEndpoints.Health, () => "ok");
        app.MapGet(ApiEndpoints.ActiveModules, () => new[] { target.Module });
        app.MapHub<SyntheticLegacyHub>(ApiEndpoints.ChatHub);
        await app.StartAsync(token);

        using var data = new PrivateSessionTestData();
        using var configuration = new ConfigurationManager();
        configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            [$"{ApiOptions.SectionName}:{nameof(ApiOptions.BaseUrl)}"] = app.Urls.Single(),
            [$"{LocalDataOptions.SectionName}:{nameof(LocalDataOptions.RootPath)}"] = data.Paths.RootPath
        });
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddBenchmark(configuration);
        await using var owned = services.BuildServiceProvider();
        var runner = owned.GetRequiredService<BenchmarkRunService>();
        var id = Guid.NewGuid();
        var started = await runner.StartBenchmarkAsync(new(id, profileId, caseId), token);
        Assert.AreEqual(id, started.RunId);

        var result = await runner.WaitForResultAsync(id, token);

        Assert.AreEqual(BenchmarkRunState.Completed, result.Status.State);
        Assert.AreEqual(1, result.Status.Counts.Uncertain);
        Assert.AreEqual(0, result.Status.Counts.Failed);
        Assert.AreEqual(1, result.Status.Counts.Correct);
        Assert.AreEqual(3, target.Calls);
        var failure = (await runner.GetFailedCasesAsync(id, null, 0, 5, token)).Cases.Single();
        Assert.AreEqual(BenchmarkOutcome.Uncertain.ToString(), failure.Outcome);
        Assert.AreEqual(1, failure.Repetition);
        Assert.AreEqual(caseId, failure.CaseId);
        Assert.AreEqual("incomplete", (await runner.CompareBenchmarksAsync(id, id, token)).Comparability);
    }

    public sealed class SyntheticLegacyHub(SyntheticLegacyTarget target) : Hub
    {
        [HubMethodName(ApiEndpoints.ChatMethod)]
        public ChatResponseDto Chat(ChatRequestDto request) => target.Reply(request);
    }

    public sealed class SyntheticLegacyTarget(ActiveModuleDto module, string prompt, ExtractionResponseDto extraction)
    {
        private int _calls;

        public ActiveModuleDto Module { get; } = module;
        public int Calls => Volatile.Read(ref _calls);

        public ChatResponseDto Reply(ChatRequestDto request)
        {
            Assert.AreEqual(Module.ModuleId, request.ModuleId);
            Assert.AreEqual(prompt, request.Prompt);
            if (Interlocked.Increment(ref _calls) == 2)
            {
                throw new HubException("Synthetic response loss.");
            }

            return new ChatResponseDto(JsonSerializer.Serialize(extraction, JsonSerializerOptions.Web)) { RuntimeRevision = Module.RuntimeRevision };
        }
    }
}
