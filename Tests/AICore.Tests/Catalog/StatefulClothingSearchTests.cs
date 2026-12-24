namespace AICore.Tests.Catalog;

[TestClass]
public sealed class StatefulClothingSearchTests(TestContext context)
{
    private const int ContextWindow = 8_192;
    private const int Total = 12;
    private const string First = "Fekete pólót kérek.";
    private const string Update = "Inkább XL-eset, legfeljebb 10000 forintért.";
    private const string Remove = "Az ár már nem számít. Kék is lehet.";
    private const string InvalidCurrency = "Inkább euróban.";
    private const string StartAgain = "Most mutass inkább cipőket.";
    private static readonly ClothingSearchLabels Labels = new("{0} product families · page {1}", "Rating {0:0.0} ({1})", "{0} in stock",
        "Out of stock", "Sale · original price {0} {1}", "/next · Next results page", "No next page", "Start a new search", "Clarify the criteria");

    [TestMethod]
    public async Task StoresValidatedFiltersAcrossRestartAndIsolatesSessionHistories()
    {
        var token = context.CancellationToken;
        using var data = new PrivateSessionTestData();
        using var index = new SyntheticClothingIndex(SeedGenerator.DevelopmentIndexName);
        index.SearchReply = DefaultPage;
        var provider = new SyntheticChat.Provider((request, _) => Task.FromResult(Reply(request.UserPrompt switch
        {
            First => """
                {"intent":"productSearch","edits":[
                {"operation":"set","evidence":"Fekete","condition":{"field":"color","kind":"required","match":"exactMatch","values":["fekete"]}},
                {"operation":"set","evidence":"pólót","condition":{"field":"productType","kind":"required","match":"exactMatch","values":["póló"]}}]}
                """,
            Update => """
                {"intent":"productSearch","edits":[
                {"operation":"set","evidence":"XL-eset","condition":{"field":"size","kind":"required","match":"exactMatch","values":["XL"]}},
                {"operation":"set","evidence":"legfeljebb 10000 forintért","condition":{"field":"price","kind":"required","match":"range","maximum":10000}}]}
                """,
            Remove => """
                {"intent":"productSearch","edits":[
                {"operation":"remove","evidence":"Az ár már nem számít","removeField":"price"},
                {"operation":"set","evidence":"Kék is lehet","condition":{"field":"color","kind":"required","match":"anyOf","values":["fekete","kék"]}}]}
                """,
            InvalidCurrency => """
                {"intent":"productSearch","edits":[
                {"operation":"set","evidence":"euróban","condition":{"field":"currency","kind":"required","match":"exactMatch","values":["EUR"]}}]}
                """,
            StartAgain => """
                {"intent":"productSearch","reset":true,"resetEvidence":"Most mutass inkább cipőket","edits":[
                {"operation":"set","evidence":"cipőket","condition":{"field":"category","kind":"required","match":"exactMatch","values":["lábbelik"]}}]}
                """,
            _ => throw new AssertFailedException("The synthetic model received an unexpected prompt.")
        })));
        var productSearch = AdvancedClothingQueryTests.OpenSearch(index);
        Guid sessionId;
        Guid mainHistory;
        var unrelatedTranscript = new string('x', ContextWindow * 2);

        using (var initial = data.OpenServices(token, models: [SyntheticChat.Model(contextWindow: ContextWindow)]))
        {
            var sessions = initial.GetRequiredService<SessionService>();
            var created = sessions.Create(new CreateSessionRequestDto(Guid.NewGuid()), "Clothing", token).Detail;
            sessionId = created.Session.SessionId;
            mainHistory = created.MainHistoryId;
            var chat = CreateChat(sessions, productSearch, provider);
            var reply = await SendAsync(chat, First, sessionId, mainHistory, token);
            Assert.IsNotNull(reply.ClothingSearch);
            StringAssert.Contains(reply.Text, Labels.NextPage);
            Assert.IsNotNull(reply.Turn);

            var otherTurn = sessions.BeginTurn(new ChatTurnStart(sessionId, mainHistory, Guid.NewGuid(), reply.Turn.Route, "Earlier text"), token);
            var stored = sessions.FinishTurn(new ChatTurnFinish(sessionId, otherTurn.Receipt.RequestId, ChatTurnStatus.Completed,
                new ChatResponseDto(unrelatedTranscript)), token);
            Assert.AreEqual(unrelatedTranscript.Length, stored.Response?.Text.Length);
        }

        using var restarted = data.OpenServices(token, models: [SyntheticChat.Model(contextWindow: ContextWindow)]);
        var service = restarted.GetRequiredService<SessionService>();
        var resumed = CreateChat(service, productSearch, provider);
        var updated = await SendAsync(resumed, Update, sessionId, mainHistory, token);
        Assert.IsNotNull(updated.ClothingSearch);
        Assert.AreEqual("póló", ByField(updated.ClothingSearch, ClothingSearchField.ProductType).Values?.Single());
        Assert.AreEqual("XL", ByField(updated.ClothingSearch, ClothingSearchField.Size).Values?.Single());
        Assert.AreEqual(10_000m, ByField(updated.ClothingSearch, ClothingSearchField.Price).Maximum);
        var modelRequest = provider.Requests.Last();
        Assert.IsEmpty(modelRequest.History);
        StringAssert.Contains(modelRequest.SystemPrompt, "Validated criteria for this history");
        Assert.IsFalse(modelRequest.SystemPrompt.Contains("SYN-01-02", StringComparison.Ordinal));
        Assert.IsFalse(modelRequest.SystemPrompt.Contains(unrelatedTranscript, StringComparison.Ordinal));

        var removed = await SendAsync(resumed, Remove, sessionId, mainHistory, token);
        Assert.IsNotNull(removed.ClothingSearch);
        Assert.IsFalse(removed.ClothingSearch.Criteria.Conditions.Any(condition => condition.Field == ClothingSearchField.Price));
        CollectionAssert.AreEqual(new[] { "fekete", "kék" }, ByField(removed.ClothingSearch, ClothingSearchField.Color).Values);
        var searches = CountSearches(index);
        var invalid = await SendAsync(resumed, InvalidCurrency, sessionId, mainHistory, token);
        Assert.IsNull(invalid.ClothingSearch);
        Assert.AreEqual(Labels.CriteriaRejected, invalid.Text);
        Assert.AreEqual(searches, CountSearches(index));

        var newHistory = await resumed.ExecuteAsync(new ChatRequestDto("/next")
        {
            SessionId = sessionId,
            HistoryId = mainHistory,
            RequestId = Guid.NewGuid(),
            Branch = new(HistoryPurpose.Task, "Shoes")
        }, Guid.NewGuid(), token);
        Assert.AreEqual(Labels.PageUnavailable, newHistory.Text);
        Assert.IsNotNull(newHistory.Turn);
        var branch = newHistory.Turn.HistoryId;
        Assert.AreNotEqual(mainHistory, branch);
        index.SearchReply = _ => AdvancedClothingQueryTests.PageResponse(0, []);
        var reset = await SendAsync(resumed, StartAgain, sessionId, branch, token);
        Assert.IsNotNull(reset.ClothingSearch);
        Assert.HasCount(1, reset.ClothingSearch.Criteria.Conditions);
        Assert.AreEqual("lábbelik", ByField(reset.ClothingSearch, ClothingSearchField.Category).Values?.Single());

        index.SearchReply = DefaultPage;
        var before = service.GetUsage(sessionId, null, token);
        var calls = provider.Requests.Count;
        var pageRequest = new ChatRequestDto("/next") { SessionId = sessionId, HistoryId = mainHistory, RequestId = Guid.NewGuid() };
        var later = await resumed.ExecuteAsync(pageRequest, Guid.NewGuid(), token);
        Assert.IsNotNull(later.ClothingSearch);
        Assert.AreEqual(ClothingSearchCriteria.PageSize, later.ClothingSearch.Offset);
        Assert.IsFalse(later.ClothingSearch.HasNextPage);
        Assert.AreEqual("XL", ByField(later.ClothingSearch, ClothingSearchField.Size).Values?.Single());
        Assert.IsFalse(later.ClothingSearch.Criteria.Conditions.Any(condition => condition.Field == ClothingSearchField.Category));
        var replay = await resumed.ExecuteAsync(pageRequest, Guid.NewGuid(), token);
        Assert.AreEqual(later.ClothingSearch.Offset, replay.ClothingSearch?.Offset);
        Assert.AreEqual(calls, provider.Requests.Count);
        var after = service.GetUsage(sessionId, null, token);
        Assert.AreEqual(before.ReportedCallCount, after.ReportedCallCount);
        Assert.AreEqual(before.ReportedTokens, after.ReportedTokens);
        Assert.AreEqual(0L, after.ReservedCallCount);
    }

    [TestMethod]
    public async Task RejectsStaleContinuationWithoutInvokingTheProviderOrRewritingState()
    {
        var token = context.CancellationToken;
        using var data = new PrivateSessionTestData();
        using var services = data.OpenServices(token, models: [SyntheticChat.Model(contextWindow: ContextWindow)]);
        using var index = new SyntheticClothingIndex(SeedGenerator.DevelopmentIndexName) { SearchReply = DefaultPage };
        var provider = new SyntheticChat.Provider((_, _) => Task.FromResult(Reply("""
            {"intent":"productSearch","allProducts":true,"resetEvidence":"A teljes katalógust kérem","edits":[]}
            """)));
        var sessions = services.GetRequiredService<SessionService>();
        var created = sessions.Create(new CreateSessionRequestDto(Guid.NewGuid()), "Clothing", token).Detail;
        var chat = CreateChat(sessions, AdvancedClothingQueryTests.OpenSearch(index), provider);
        var previous = await SendAsync(chat, "A teljes katalógust kérem", created.Session.SessionId, created.MainHistoryId, token);
        Assert.IsNotNull(previous.ClothingSearch);
        Assert.IsTrue(previous.ClothingSearch.HasNextPage);

        index.SequenceNumber = 20;
        var searches = CountSearches(index);
        var stale = await SendAsync(chat, "/next", created.Session.SessionId, created.MainHistoryId, token);
        Assert.AreEqual(Labels.PageStale, stale.Text);
        Assert.IsNull(stale.ClothingSearch);
        Assert.HasCount(1, provider.Requests);
        Assert.AreEqual(searches, CountSearches(index));
        Assert.IsNotNull(stale.Turn);
        var current = sessions.GetLatestClothingSearch(stale.Turn, token);
        Assert.AreEqual(previous.ClothingSearch.CatalogRevision, current?.CatalogRevision);
        Assert.AreEqual(0, current?.Offset);
    }

    [TestMethod]
    public async Task GroundsNewBrandsAndPreservesPreviouslyValidatedAlternatives()
    {
        const string invented = "Pólót kérek.";
        const string explicitBrand = "Esőkabátot kérek Maple Verge márkából.";
        const string alternative = "Az Alder Thread is jó.";
        const string unrelated = "Az Amber Loom is jó.";
        const string reset = "Kezdj új keresést, pólót kérek.";
        var token = context.CancellationToken;
        using var data = new PrivateSessionTestData();
        using var services = data.OpenServices(token, models: [SyntheticChat.Model(contextWindow: ContextWindow)]);
        using var index = new SyntheticClothingIndex(SeedGenerator.DevelopmentIndexName) { SearchReply = DefaultPage };
        var provider = new SyntheticChat.Provider((request, _) => Task.FromResult(Reply(request.UserPrompt switch
        {
            invented => """
                {"intent":"productSearch","edits":[
                {"operation":"set","evidence":"Pólót kérek","condition":{"field":"brand","kind":"required","match":"exactMatch","values":["Maple Verge"]}}]}
                """,
            explicitBrand => """
                {"intent":"productSearch","edits":[
                {"operation":"set","evidence":"Maple Verge","condition":{"field":"brand","kind":"required","match":"exactMatch","values":["Maple Verge"]}},
                {"operation":"set","evidence":"Esőkabátot","condition":{"field":"productType","kind":"required","match":"exactMatch","values":["esőkabát"]}}]}
                """,
            alternative => """
                {"intent":"productSearch","edits":[
                {"operation":"set","evidence":"Alder Thread","condition":{"field":"brand","kind":"required","match":"anyOf","values":["Maple Verge","Alder Thread"]}}]}
                """,
            unrelated => """
                {"intent":"productSearch","edits":[
                {"operation":"set","evidence":"Amber Loom","condition":{"field":"brand","kind":"required","match":"anyOf","values":["Maple Verge","Juniper Arc"]}}]}
                """,
            reset => """
                {"intent":"productSearch","reset":true,"resetEvidence":"Kezdj új keresést","edits":[
                {"operation":"set","evidence":"pólót kérek","condition":{"field":"brand","kind":"required","match":"exactMatch","values":["Maple Verge"]}}]}
                """,
            _ => throw new AssertFailedException("Unexpected synthetic input.")
        })));
        var sessions = services.GetRequiredService<SessionService>();
        var created = sessions.Create(new CreateSessionRequestDto(Guid.NewGuid()), "Clothing", token).Detail;
        var chat = CreateChat(sessions, AdvancedClothingQueryTests.OpenSearch(index), provider);

        Task<ChatResponseDto> Send(string prompt) => SendAsync(chat, prompt, created.Session.SessionId, created.MainHistoryId, token);

        Assert.AreEqual(ClothingSearchOutcome.InvalidCriteria, (await Send(invented)).ClothingSearchOutcome);
        Assert.AreEqual(0, CountSearches(index));
        var first = await Send(explicitBrand);
        Assert.IsNotNull(first.ClothingSearch);
        CollectionAssert.AreEqual(new[] { "maple verge" }, ByField(first.ClothingSearch, ClothingSearchField.Brand).Values);
        var second = await Send(alternative);
        Assert.IsNotNull(second.ClothingSearch);
        CollectionAssert.AreEqual(new[] { "maple verge", "alder thread" }, ByField(second.ClothingSearch, ClothingSearchField.Brand).Values);
        Assert.AreEqual(2, CountSearches(index));

        var rejected = await Send(unrelated);
        Assert.AreEqual(ClothingSearchOutcome.InvalidCriteria, rejected.ClothingSearchOutcome);
        Assert.IsNotNull(rejected.Turn);
        var stored = sessions.GetLatestClothingSearch(rejected.Turn, token);
        Assert.IsNotNull(stored);
        CollectionAssert.AreEqual(new[] { "maple verge", "alder thread" }, ByField(stored, ClothingSearchField.Brand).Values);
        Assert.AreEqual(ClothingSearchOutcome.InvalidCriteria, (await Send(reset)).ClothingSearchOutcome);
        Assert.AreEqual(2, CountSearches(index));
        Assert.HasCount(5, provider.Requests);
    }

    private static PromptOrchestrator CreateChat(SessionService sessions, IClothingProductSearch catalog, SyntheticChat.Provider provider)
    {
        var executor = new LlmCallExecutor(sessions, NullLogger<LlmCallExecutor>.Instance);
        return new PromptOrchestrator([CreateModule(sessions, catalog, provider, executor)], sessions, NullLogger<PromptOrchestrator>.Instance);
    }

    internal static ClothingSearchModule CreateModule(SessionService sessions, IClothingProductSearch catalog, SyntheticChat.Provider provider,
        LlmCallExecutor executor, ChatRuntimeRevisionDto? benchmarkRuntime = null)
    {
        var extraction = new ClothingExtraction(provider, executor, NullLogger<ClothingExtraction>.Instance);
        var plugin = new ClothingSearchPlugin(catalog, NullLogger<ClothingSearchPlugin>.Instance);
        var runtime = benchmarkRuntime ?? new ChatRuntimeRevisionDto(ClothingSearchModule.ModuleId, "test", "Synthetic", "test-model", false, null, null, 5);
        return new ClothingSearchModule(extraction, plugin, NullLogger<ClothingSearchModule>.Instance, runtime,
            "Help", "Clarify", "No products", "Clothing results", sessions, Labels);
    }

    private static Task<ChatResponseDto> SendAsync(PromptOrchestrator chat, string prompt, Guid session, Guid history, CancellationToken token) =>
        chat.ExecuteAsync(new ChatRequestDto(prompt) { SessionId = session, HistoryId = history, RequestId = Guid.NewGuid() }, Guid.NewGuid(), token);

    internal static LlmResponseDto Reply(string json) => new(json) { Usage = new ModelTokensDto(50, 10, 60), ModelId = "test-model" };

    private static int CountSearches(SyntheticClothingIndex index) => index.Requests.Count(entry => entry.Path.EndsWith("/_search", StringComparison.Ordinal));

    private static ClothingSearchConditionDto ByField(ClothingSearchPageDto page, ClothingSearchField field) =>
        page.Criteria.Conditions.Single(condition => condition.Field == field);

    private static object DefaultPage(JsonElement request)
    {
        var offset = request.GetProperty("from").GetInt32();
        var count = Math.Min(ClothingSearchCriteria.PageSize, Total - offset);
        var matches = Enumerable.Range(offset + 1, count).Select(number => new AdvancedClothingQueryTests.MatchingFamily(
            AdvancedClothingQueryTests.SampleFamily(FormattableString.Invariant($"SYN-{number:D2}")), [1])).ToArray();
        return AdvancedClothingQueryTests.PageResponse(Total, matches);
    }
}
