namespace AICore.Tests.Providers;

[TestClass]
public sealed class ProviderClientTests(TestContext context)
{
    private const string SyntheticApiKey = "synthetic-provider-key";
    private static readonly LlmRequestDto Request = new("current", "policy")
    {
        History = [new(HistoryEntryRole.User, "prior"), new(HistoryEntryRole.Assistant, "answer")],
        ContextWindowTokens = 256,
        MaxOutputTokens = 32
    };

    [TestMethod]
    public async Task OpenAiCompletionMapsUsageAndSendsTypedHistory()
    {
        const string events = """
            event: response.output_text.delta
            data: {"type":"response.output_text.delta","sequence_number":1,"item_id":"msg","output_index":0,"content_index":0,"delta":"answer"}

            event: response.completed
            data: {"type":"response.completed","sequence_number":2,"response":{"status":"completed","model":"test-openai","usage":{"input_tokens":31,"output_tokens":12,"total_tokens":43,"input_tokens_details":{"cached_tokens":9,"cache_write_tokens":4},"output_tokens_details":{"reasoning_tokens":7}}}}

            """;
        using var data = new PrivateSessionTestData();
        using var handler = new ProviderHandler(events + "\n", "text/event-stream");
        using var http = CreateHttpClient(handler);
        using var authentication = new ChatGptAuthentication(http, data.Paths.ChatGptDirectory);
        var connection = Connection();
        connection.ApiKey = SyntheticApiKey;
        using var client = new OpenAiClient(http, connection, authentication, NullLogger<OpenAiClient>.Instance);
        var response = await client.ChatAsync(Request, context.CancellationToken);
        Assert.AreEqual(new AuthenticationHeaderValue("Bearer", SyntheticApiKey), handler.Authorization);
        Assert.AreEqual("answer", response.Text);
        Assert.AreEqual("test-openai", response.ModelId);
        Assert.AreEqual(new ModelTokensDto(31, 12, 43, 9, 7, 4), response.Usage);
        Assert.IsNotNull(handler.Body);
        using var request = JsonDocument.Parse(handler.Body);
        var input = request.RootElement.GetProperty("input").EnumerateArray().ToArray();
        CollectionAssert.AreEqual(new[] { "user", "assistant", "user" }, input.Select(item => item.GetProperty("role").GetString()).ToArray());
        CollectionAssert.AreEqual(new[] { "prior", "answer", "current" }, input.Select(item => item.GetProperty("content").GetString()).ToArray());
        Assert.AreEqual(32, request.RootElement.GetProperty("max_output_tokens").GetInt32());
        Assert.IsFalse(request.RootElement.GetProperty("store").GetBoolean());
        Assert.AreEqual(1, handler.RequestCount);
    }

    [TestMethod]
    public async Task OpenAiRejectsInvalidApiKeyWithoutRetrying()
    {
        using var data = new PrivateSessionTestData();
        using var handler = new ProviderHandler("""{"error":{"code":"invalid_api_key"}}""", "application/json", HttpStatusCode.Unauthorized);
        using var http = CreateHttpClient(handler);
        using var authentication = new ChatGptAuthentication(http, data.Paths.ChatGptDirectory);
        var connection = Connection();
        connection.ApiKey = SyntheticApiKey;
        using var client = new OpenAiClient(http, connection, authentication, NullLogger<OpenAiClient>.Instance);

        var failure = await Assert.ThrowsExactlyAsync<LlmClientException>(() => client.ChatAsync(Request, context.CancellationToken));

        Assert.AreEqual(ChatErrorCode.InvalidApiKey, failure.Code);
        Assert.AreEqual(HttpStatusCode.Unauthorized, failure.StatusCode);
        Assert.AreEqual(1, handler.RequestCount);
    }

    [TestMethod]
    public void ConnectionValidationRejectsCredentialsOverRemoteHttpAndMixedAuthentication()
    {
        var connection = Connection();
        connection.Id = "synthetic";
        connection.Provider = LlmConnectionValidation.OpenAiProvider;
        connection.ApiKey = SyntheticApiKey;
        Assert.IsNull(LlmConnectionValidation.FindError([connection]));
        connection.Endpoint = new Uri("http://synthetic.invalid/");
        Assert.IsNotNull(LlmConnectionValidation.FindError([connection]));
        connection.Endpoint = new Uri("https://api.openai.com/v1/");
        connection.MaxTokens = null;
        connection.UseChatGPT = true;
        Assert.IsNotNull(LlmConnectionValidation.FindError([connection]));
        connection.ApiKey = string.Empty;
        Assert.IsNull(LlmConnectionValidation.FindError([connection]));
    }

    [TestMethod]
    public async Task OpenAiIncompleteResponsePreservesItsReportedUsage()
    {
        const string events = """
            event: response.incomplete
            data: {"type":"response.incomplete","sequence_number":1,"response":{"status":"incomplete","incomplete_details":{"reason":"max_output_tokens"},"usage":{"input_tokens":18,"output_tokens":16,"total_tokens":34}}}

            """;
        using var data = new PrivateSessionTestData();
        using var handler = new ProviderHandler(events + "\n", "text/event-stream");
        using var http = CreateHttpClient(handler);
        using var authentication = new ChatGptAuthentication(http, data.Paths.ChatGptDirectory);
        using var client = new OpenAiClient(http, Connection(), authentication, NullLogger<OpenAiClient>.Instance);
        var failure = await Assert.ThrowsExactlyAsync<LlmClientException>(() => client.ChatAsync(Request, context.CancellationToken));
        Assert.AreEqual(new ModelTokensDto(18, 16, 34), failure.Usage);
        Assert.AreEqual(1, handler.RequestCount);
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task OllamaMapsOptionalCountsAndAppliesTheContextAndOutputCaps(bool reportsUsage)
    {
        var payload = reportsUsage
            ? """{"model":"test-ollama","done":true,"message":{"role":"assistant","content":"answer"},"prompt_eval_count":24,"eval_count":11,"prompt_eval_cached_count":3}"""
            : """{"model":"test-ollama","done":true,"message":{"role":"assistant","content":"answer"}}""";
        using var handler = new ProviderHandler(payload, "application/json");
        using var http = CreateHttpClient(handler);
        using var client = new OllamaClient(http, Connection(), NullLogger<OllamaClient>.Instance);
        var response = await client.ChatAsync(Request, context.CancellationToken);
        Assert.AreEqual("test-ollama", response.ModelId);
        Assert.AreEqual(reportsUsage ? new ModelTokensDto(24, 11, 35, 3) : null, response.Usage);
        Assert.IsNotNull(handler.Body);
        using var request = JsonDocument.Parse(handler.Body);
        var messages = request.RootElement.GetProperty("messages").EnumerateArray().ToArray();
        CollectionAssert.AreEqual(new[] { "system", "user", "assistant", "user" },
            messages.Select(item => item.GetProperty("role").GetString()).ToArray());
        var options = request.RootElement.GetProperty("options");
        Assert.AreEqual(256, options.GetProperty("num_ctx").GetInt32());
        Assert.AreEqual(32, options.GetProperty("num_predict").GetInt32());
        Assert.AreEqual(1, handler.RequestCount);
    }

    [TestMethod]
    [DataRow(HttpStatusCode.Unauthorized, ChatErrorCode.AuthenticationRequired)]
    [DataRow(HttpStatusCode.Forbidden, ChatErrorCode.PermissionDenied)]
    [DataRow(HttpStatusCode.NotFound, ChatErrorCode.ModelNotFound)]
    [DataRow(HttpStatusCode.TooManyRequests, ChatErrorCode.RateLimit)]
    [DataRow(HttpStatusCode.RequestTimeout, ChatErrorCode.ProviderTimeout)]
    [DataRow(HttpStatusCode.BadGateway, ChatErrorCode.ProviderUnavailable)]
    [DataRow(HttpStatusCode.BadRequest, ChatErrorCode.InvalidProviderResponse)]
    public async Task OllamaPreservesTypedHttpFailures(HttpStatusCode status, ChatErrorCode expected)
    {
        using var handler = new ProviderHandler("{}", "application/json", status);
        using var http = CreateHttpClient(handler);
        using var client = new OllamaClient(http, Connection(), NullLogger<OllamaClient>.Instance);

        var failure = await Assert.ThrowsExactlyAsync<LlmClientException>(() => client.ChatAsync(Request, context.CancellationToken));

        Assert.AreEqual(expected, failure.Code);
        Assert.AreEqual(status, failure.StatusCode);
        Assert.AreEqual(1, handler.RequestCount);
    }

    [TestMethod]
    [DataRow("{\"done\":false,\"done\":true,\"message\":{\"role\":\"assistant\",\"content\":\"answer\"}}")]
    [DataRow("{\"done\":true,\"message\":{\"role\":\"user\",\"content\":\"answer\"}}")]
    public async Task OllamaRejectsAmbiguousOrNonAssistantResponses(string payload)
    {
        using var handler = new ProviderHandler(payload, "application/json");
        using var http = CreateHttpClient(handler);
        using var client = new OllamaClient(http, Connection(), NullLogger<OllamaClient>.Instance);

        var failure = await Assert.ThrowsExactlyAsync<LlmClientException>(() => client.ChatAsync(Request, context.CancellationToken));

        Assert.AreEqual(ChatErrorCode.InvalidProviderResponse, failure.Code);
        Assert.AreEqual(1, handler.RequestCount);
    }

    private static HttpClient CreateHttpClient(ProviderHandler handler) => new(handler, disposeHandler: false)
    {
        BaseAddress = new Uri("https://synthetic.invalid/")
    };

    private static LlmConnectionOptions Connection() => new()
    {
        Endpoint = new Uri("https://synthetic.invalid/"),
        ModelId = "test-model",
        TimeoutSeconds = 5,
        MaxTokens = 128
    };

    private sealed class ProviderHandler(string payload, string mediaType, HttpStatusCode status = HttpStatusCode.OK) : HttpMessageHandler
    {
        public string? Body { get; private set; }
        public AuthenticationHeaderValue? Authorization { get; private set; }
        public int RequestCount { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            RequestCount++;
            Authorization = request.Headers.Authorization;
            Body = request.Content is { } content ? await content.ReadAsStringAsync(cancellationToken) : null;
            return new HttpResponseMessage(status) { Content = new StringContent(payload, Encoding.UTF8, mediaType) };
        }
    }
}
