namespace AICore.Tests.Sessions;

internal static class SyntheticChat
{
    public static SessionModelOptions Model(string id = "test", bool priced = true, int contextWindow = 2048) => new()
    {
        ConnectionId = id,
        Provider = "Synthetic",
        ModelId = "test-model",
        ContextWindowTokens = contextWindow,
        MaxOutputTokens = 16,
        Tariff = priced ? new SessionTariffOptions
        {
            Revision = "test-pricing-v1",
            Source = new Uri("https://example.test/tariff"),
            Currency = "USD",
            MaxInputTokens = contextWindow,
            InputMicrosPerMillion = 1_000_000,
            CachedInputMicrosPerMillion = 100_000,
            CacheWriteMicrosPerMillion = 1_000_000,
            OutputMicrosPerMillion = 1_000_000
        } : null
    };

    public static (PromptOrchestrator Chat, Provider Provider) Build(SessionService sessions, Provider? provider = null, Action? beforeModel = null)
    {
        var client = provider ?? new Provider();
        var executor = new LlmCallExecutor(sessions, NullLogger<LlmCallExecutor>.Instance);
        return (new PromptOrchestrator([new Module(executor, client, beforeModel: beforeModel)], sessions, NullLogger<PromptOrchestrator>.Instance), client);
    }

    public static LlmResponseDto Reply(LlmRequestDto request) => new($"Reply {request.UserPrompt}")
    {
        ModelId = "test-model-reported",
        Usage = new ModelTokensDto(50, 10, 60)
    };

    internal sealed class Provider(Func<LlmRequestDto, CancellationToken, Task<LlmResponseDto>>? respond = null) : ILLMClient
    {
        public ConcurrentQueue<LlmRequestDto> Requests { get; } = new();

        public Task<LlmResponseDto> ChatAsync(LlmRequestDto request, CancellationToken cancellationToken)
        {
            Requests.Enqueue(request);
            return respond is null ? Task.FromResult(Reply(request)) : respond(request, cancellationToken);
        }
    }

    internal sealed class Module(LlmCallExecutor executor, Provider provider, string id = "test", Action? beforeModel = null) : IChatModule
    {
        public string Id => id;
        public ChatRuntimeRevisionDto RuntimeSettings { get; } = new(id, id, "Synthetic", "test-model", false, null, null, 5);

        public Task<ActiveModuleDto> DescribeAsync(CancellationToken cancellationToken) =>
            Task.FromResult(new ActiveModuleDto(Id, RuntimeSettings.Provider, RuntimeSettings.ModelId));

        public async Task<ChatResponseDto> ExecuteAsync(ChatPrompt prompt, SessionTurnContext? context, CancellationToken cancellationToken)
        {
            beforeModel?.Invoke();
            var result = await executor.ExecuteAsync(provider, new LlmRequestDto(prompt.Text, "policy"), context, cancellationToken);
            return new ChatResponseDto(result.Response.Text)
            {
                RuntimeRevision = RuntimeSettings with { MaxTokens = result.MaxOutputTokens, ContextWindowTokens = result.ContextWindowTokens }
            };
        }
    }
}
