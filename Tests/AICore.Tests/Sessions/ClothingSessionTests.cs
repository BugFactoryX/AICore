namespace AICore.Tests.Sessions;

[TestClass]
public sealed class ClothingSessionTests(TestContext context)
{
    [TestMethod]
    public async Task ClothingFollowUpGroundsFiltersInTheUserWindowOnly()
    {
        var cancellationToken = context.CancellationToken;
        using var data = new PrivateSessionTestData();
        using var services = data.OpenServices(cancellationToken, models: [SyntheticChat.Model(contextWindow: 4096)]);
        var sessions = services.GetRequiredService<SessionService>();
        var provider = new SyntheticChat.Provider((request, _) => Task.FromResult(new LlmResponseDto(request.UserPrompt switch
        {
            "Piros pólót keresek." => """
                {"intent":"productSearch","conditions":[{"kind":"required","field":"color","value":"piros","evidence":"Piros"},{"kind":"required","field":"productType","value":"póló","evidence":"pólót"}]}
                """,
            "Ugyanez XL méretben." => """
                {"intent":"productSearch","conditions":[{"kind":"required","field":"color","value":"piros","evidence":"Piros"},{"kind":"required","field":"productType","value":"póló","evidence":"pólót"},{"kind":"required","field":"size","value":"XL","evidence":"XL"}]}
                """,
            _ => """
                {"intent":"productSearch","conditions":[{"kind":"required","field":"brand","value":"Nike","evidence":"Nike"}]}
                """
        })));
        var catalog = new RecordingSearch();
        var executor = new LlmCallExecutor(sessions, NullLogger<LlmCallExecutor>.Instance);
        var extraction = new ClothingExtraction(provider, executor, NullLogger<ClothingExtraction>.Instance);
        var plugin = new ClothingSearchPlugin(catalog, NullLogger<ClothingSearchPlugin>.Instance);
        var runtime = new ChatRuntimeRevisionDto(ClothingSearchModule.ModuleId, "test", "Synthetic", "test-model", false, null, null, 5);
        var module = new ClothingSearchModule(extraction, plugin, NullLogger<ClothingSearchModule>.Instance,
            runtime, "Help", "Clarify", "Nike XL", "Results");
        var chat = new PromptOrchestrator([module], sessions, NullLogger<PromptOrchestrator>.Instance);
        var session = sessions.Create(new CreateSessionRequestDto(Guid.NewGuid()), "Test", cancellationToken).Detail;

        Task<ChatResponseDto> SendAsync(string text) => chat.ExecuteAsync(new ChatRequestDto(text)
        {
            SessionId = session.Session.SessionId,
            RequestId = Guid.NewGuid()
        }, Guid.NewGuid(), cancellationToken);

        var first = await SendAsync("Piros pólót keresek.");
        Assert.AreEqual(ChatTurnStatus.Completed, first.Turn?.Status);
        var second = await SendAsync("Ugyanez XL méretben.");
        Assert.AreEqual(ChatTurnStatus.Completed, second.Turn?.Status);
        Assert.AreEqual(4096, second.RuntimeRevision?.ContextWindowTokens);
        Assert.HasCount(2, catalog.Searches);
        CollectionAssert.AreEquivalent(new[] { "piros", "póló", "XL" }, catalog.Searches[^1].Select(condition => condition.Value).ToArray());
        var ungrounded = await SendAsync("És a márka?");
        Assert.AreEqual("Clarify", ungrounded.Text);
        Assert.HasCount(2, catalog.Searches);
        Assert.HasCount(3, provider.Requests);
    }

    private sealed class RecordingSearch : IClothingProductSearch
    {
        public List<IReadOnlyList<ExtractionConditionDto>> Searches { get; } = [];

        public Task<ClothingCatalogRevisionDto?> GetRevisionAsync(CancellationToken cancellationToken) =>
            Task.FromResult<ClothingCatalogRevisionDto?>(new("synthetic-catalog", 1));

        public Task<IReadOnlyList<ClothingFacet>> GetFacetsAsync(CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<ClothingFacet>>(
                [new(ClothingFields.Color, ["piros"]), new(ClothingFields.ProductType, ["póló"]), new(ClothingFields.Size, ["XL"]),
                    new(ClothingFields.Brand, ["Nike"])]);

        public Task<IReadOnlyList<ClothingProduct>> FindAsync(IReadOnlyList<ExtractionConditionDto> conditions, CancellationToken cancellationToken)
        {
            Searches.Add(conditions);
            return Task.FromResult<IReadOnlyList<ClothingProduct>>([]);
        }
    }
}
