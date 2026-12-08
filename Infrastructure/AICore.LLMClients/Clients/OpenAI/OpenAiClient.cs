namespace AICore.LLMClients.Clients.OpenAI;

public sealed class OpenAiClient(HttpClient httpClient, LlmConnectionOptions configuration, ChatGptAuthentication authentication,
    ILogger<OpenAiClient> logger) : ILLMClient, IDisposable
{
    private const int MaxResponseCharacters = 128 * 1024;
    private const int MaxResponseBytes = 4 * 1024 * 1024;
    private const int MaxCatalogBytes = 1024 * 1024;
    private const int MaxErrorCodeLength = 64;
    private static readonly TimeSpan ModelDiscoveryTimeout = TimeSpan.FromSeconds(30);
    private static readonly JsonSerializerOptions StreamJson = new(JsonSerializerOptions.Web)
    {
        AllowDuplicateProperties = false,
        NumberHandling = JsonNumberHandling.Strict,
        PropertyNameCaseInsensitive = false
    };

    public static bool IsPlanEndpoint(Uri? endpoint) =>
        endpoint is { IsAbsoluteUri: true }
        && (endpoint.AbsoluteUri == ChatGptAuthentication.Resource || endpoint.AbsoluteUri == ChatGptAuthentication.Resource + "/");

    public async Task<LlmResponseDto> ChatAsync(LlmRequestDto request, CancellationToken cancellationToken)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(configuration.TimeoutSeconds));
        var started = Stopwatch.GetTimestamp();

        try
        {
            using var message = new HttpRequestMessage(HttpMethod.Post, "responses")
            {
                Content = JsonContent.Create(request.ToOpenAiRequest(configuration))
            };
            message.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));

            using var response = await SendAsync(message, deadline.Token);
            using var stream = await response.Content.ReadAsStreamAsync(deadline.Token);
            using var bounded = new BoundedResponseStream(stream);
            var text = await ReadResponseAsync(bounded, deadline.Token);
            return new LlmResponseDto(text);
        }
        finally
        {
            logger.LogInformation("OpenAI response operation ended after {DurationMs} ms.", Stopwatch.GetElapsedTime(started).TotalMilliseconds);
        }
    }

    public async Task<IReadOnlyList<ChatGptModelDto>> ListModelsAsync(CancellationToken cancellationToken)
    {
        if (!configuration.UseChatGPT)
        {
            throw new InvalidOperationException("ChatGPT model discovery requires UseChatGPT.");
        }

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(ModelDiscoveryTimeout);
        using var message = new HttpRequestMessage(HttpMethod.Get, "models");
        using var response = await SendAsync(message, deadline.Token);
        await response.Content.LoadIntoBufferAsync(MaxCatalogBytes, deadline.Token);
        var catalog = await response.Content.ReadFromJsonAsync<ChatGptModelCatalog>(deadline.Token)
            ?? throw new JsonException("OpenAI returned an empty model catalog.");

        return (catalog.Models ?? throw new JsonException("OpenAI returned an invalid model catalog."))
            .Where(model => model?.Visibility == "list" && !string.IsNullOrWhiteSpace(model.Slug))
            .Select(model => model.ToDto()).ToArray();
    }

    public void Dispose() => httpClient.Dispose();

    private async Task<HttpResponseMessage> SendAsync(HttpRequestMessage message, CancellationToken cancellationToken)
    {
        var key = configuration.ApiKey;
        if (configuration.UseChatGPT)
        {
            if (!IsPlanEndpoint(httpClient.BaseAddress) || key.Length > 0)
            {
                throw new InvalidOperationException("ChatGPT plan usage requires the official OpenAI endpoint and no API key.");
            }

            key = await authentication.GetAccessTokenAsync(cancellationToken);
        }

        if (key.Length > 0)
        {
            message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        }

        var response = await httpClient.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        if (response.IsSuccessStatusCode)
        {
            return response;
        }

        var status = response.StatusCode;
        response.Dispose();
        throw new HttpRequestException("The OpenAI request failed.", null, status);
    }

    private static async Task<string> ReadResponseAsync(Stream stream, CancellationToken cancellationToken)
    {
        var answer = new StringBuilder();
        var parser = SseParser.Create<OpenAiStreamEvent?>(stream, static (_, payload) =>
        {
            if (payload.SequenceEqual("[DONE]"u8))
            {
                return null;
            }

            if (!Utf8.IsValid(payload))
            {
                throw new JsonException("OpenAI returned invalid UTF-8 in the response stream.");
            }

            return JsonSerializer.Deserialize<OpenAiStreamEvent>(payload, StreamJson)
                ?? throw new InvalidDataException("OpenAI returned an empty event payload.");
        });
        await foreach (var item in parser.EnumerateAsync(cancellationToken))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (item.Data is not { } update)
            {
                break;
            }

            if (string.IsNullOrWhiteSpace(update.Type)
                || (item.EventType != SseParser.EventTypeDefault && item.EventType != update.Type))
            {
                throw new InvalidDataException("OpenAI returned an invalid event type.");
            }

            switch (update.Type)
            {
                case "response.output_text.delta":
                case "response.refusal.delta":
                    if (update is not { Delta: { } delta, SequenceNumber: >= 0, OutputIndex: >= 0, ContentIndex: >= 0 }
                        || string.IsNullOrWhiteSpace(update.ItemId))
                    {
                        throw new InvalidDataException("OpenAI returned an invalid text delta.");
                    }

                    if (delta.Length > MaxResponseCharacters - answer.Length)
                    {
                        throw new InvalidDataException("The OpenAI response exceeded the supported text size.");
                    }

                    answer.Append(delta);
                    break;
                case "response.completed":
                    if (update is not { SequenceNumber: >= 0, Response: { Status: "completed", Error: null, IncompleteDetails: null } })
                    {
                        throw new InvalidDataException("OpenAI returned an invalid completion event.");
                    }

                    var text = answer.ToString();
                    return string.IsNullOrWhiteSpace(text)
                        ? throw new InvalidDataException("OpenAI returned an empty response.")
                        : text;
                case "response.failed":
                case "response.incomplete":
                case "error":
                    throw CreateStreamFailure(update);
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        throw new InvalidDataException("The OpenAI stream ended before the response completed.");
    }

    private static InvalidDataException CreateStreamFailure(OpenAiStreamEvent update)
    {
        var failure = new InvalidDataException("OpenAI did not complete the response.");
        failure.Data[nameof(OpenAiStreamEvent.Type)] = update.Type;
        var code = update.Response?.Error?.Code ?? update.Response?.IncompleteDetails?.Reason ?? update.Code;
        if (code is { Length: > 0 and <= MaxErrorCodeLength } && code.All(character => char.IsAsciiLetterLower(character)
            || char.IsAsciiDigit(character) || character == '_'))
        {
            failure.Data[nameof(OpenAiStreamEvent.Code)] = code;
        }

        return failure;
    }

    // The HTTP response owns the source stream. Bound the bytes before the SSE parser buffers an event.
    private sealed class BoundedResponseStream(Stream source) : Stream
    {
        private int _remaining = MaxResponseBytes;

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            var bytes = await source.ReadAsync(buffer[..Math.Min(buffer.Length, _remaining + 1)], cancellationToken);
            if (bytes > _remaining)
            {
                throw new InvalidDataException("The OpenAI response exceeded the supported stream size.");
            }

            _remaining -= bytes;
            return bytes;
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override void Flush() => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
