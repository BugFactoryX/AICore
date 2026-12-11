namespace AICore.LLMClients.Clients.OpenAI;

public sealed class OpenAiClient(HttpClient httpClient, LlmConnectionOptions configuration, ChatGptAuthentication authentication,
    ILogger<OpenAiClient> logger) : ILLMClient, IDisposable
{
    private const int MaxResponseCharacters = 128 * 1024;
    private const int MaxResponseBytes = 4 * 1024 * 1024;
    private const int MaxCatalogBytes = 1024 * 1024;
    private const int MaxErrorBytes = 16 * 1024;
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
            return await ReadResponseAsync(bounded, deadline.Token);
        }
        catch (OperationCanceledException exception) when (!cancellationToken.IsCancellationRequested
            && (deadline.IsCancellationRequested || exception.InnerException is TimeoutException))
        {
            throw new LlmClientException(ChatErrorCode.ProviderTimeout);
        }
        catch (TimeoutException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new LlmClientException(ChatErrorCode.ProviderTimeout);
        }
        catch (ChatGptAuthenticationException exception)
        {
            cancellationToken.ThrowIfCancellationRequested();
            throw new LlmClientException(exception.Error == ChatGptAuthenticationError.ConsentRequired
                ? ChatErrorCode.PermissionDenied : ChatErrorCode.AuthenticationRequired);
        }
        catch (HttpRequestException exception)
        {
            cancellationToken.ThrowIfCancellationRequested();
            throw new LlmClientException(ClassifyFailure(exception.StatusCode, null, null), exception.StatusCode);
        }
        catch (Exception exception) when (exception is JsonException or InvalidDataException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            throw new LlmClientException(ChatErrorCode.InvalidProviderResponse);
        }
        catch (IOException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            throw new LlmClientException(ChatErrorCode.NetworkError);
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

        using (response)
        {
            var error = await ReadErrorAsync(response.Content, cancellationToken);
            throw new LlmClientException(ClassifyFailure(response.StatusCode, error?.Code, error?.Type), response.StatusCode);
        }
    }

    private static async Task<LlmResponseDto> ReadResponseAsync(Stream stream, CancellationToken cancellationToken)
    {
        var answer = new StringBuilder();
        OpenAiStreamEvent? textOrigin = null;
        var refused = false;
        var lastSequence = -1;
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
                || (item.EventType != SseParser.EventTypeDefault && item.EventType != update.Type)
                || update.SequenceNumber <= lastSequence)
            {
                throw new InvalidDataException("OpenAI returned an invalid event type.");
            }

            if (update.SequenceNumber is { } sequence)
            {
                lastSequence = sequence;
            }

            switch (update.Type)
            {
                case "response.output_text.delta":
                    if (update.Delta is not { } delta || !HasContentPosition(update)
                        || (textOrigin is not null && (update.ItemId != textOrigin.ItemId
                            || update.OutputIndex != textOrigin.OutputIndex || update.ContentIndex != textOrigin.ContentIndex)))
                    {
                        throw new InvalidDataException("OpenAI returned an invalid or unsupported text delta.");
                    }

                    textOrigin ??= update;
                    if (delta.Length > MaxResponseCharacters - answer.Length)
                    {
                        throw new InvalidDataException("The OpenAI response exceeded the supported text size.");
                    }

                    answer.Append(delta);
                    break;
                case "response.refusal.delta":
                case "response.refusal.done":
                    if (!HasContentPosition(update) || (update.Delta ?? update.Refusal) is not { Length: > 0 })
                    {
                        throw new InvalidDataException("OpenAI returned an invalid refusal event.");
                    }

                    refused = true;
                    break;
                case "response.completed":
                    if (update is not { SequenceNumber: >= 0, Response: { Status: "completed", Error: null, IncompleteDetails: null } completion })
                    {
                        throw new InvalidDataException("OpenAI returned an invalid completion event.");
                    }

                    if (refused)
                    {
                        throw new LlmClientException(ChatErrorCode.Refusal, usage: completion.Usage.ToDto(), modelId: completion.Model);
                    }

                    var text = answer.ToString();
                    return string.IsNullOrWhiteSpace(text)
                        ? throw new LlmClientException(ChatErrorCode.InvalidProviderResponse, usage: completion.Usage.ToDto(), modelId: completion.Model)
                        : new LlmResponseDto(text) { Usage = completion.Usage.ToDto(), ModelId = completion.Model };
                case "response.failed":
                case "response.incomplete":
                case "error":
                    throw new LlmClientException(ClassifyFailure(null,
                        update.Response?.Error?.Code ?? update.Response?.IncompleteDetails?.Reason ?? update.Code,
                        update.Response?.Error?.Type ?? update.Type), usage: update.Response?.Usage.ToDto(), modelId: update.Response?.Model);
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        throw new InvalidDataException("The OpenAI stream ended before the response completed.");
    }

    private static bool HasContentPosition(OpenAiStreamEvent update) =>
        update is { SequenceNumber: >= 0, OutputIndex: >= 0, ContentIndex: >= 0 } && !string.IsNullOrWhiteSpace(update.ItemId);

    private static async Task<OpenAiError?> ReadErrorAsync(HttpContent content, CancellationToken cancellationToken)
    {
        try
        {
            await content.LoadIntoBufferAsync(MaxErrorBytes, cancellationToken);
            return (await content.ReadFromJsonAsync<OpenAiErrorResponse>(StreamJson, cancellationToken))?.Error;
        }
        catch (Exception exception) when (exception is HttpRequestException or JsonException or IOException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return null;
        }
    }

    private static ChatErrorCode ClassifyFailure(HttpStatusCode? status, string? code, string? type)
    {
        return (code ?? type) switch
        {
            "invalid_api_key" => ChatErrorCode.InvalidApiKey,
            "authentication_required" or "invalid_token" or "subscription_sharing_invalid_user" => ChatErrorCode.AuthenticationRequired,
            "permission_denied" or "chatpass_v2_scope_not_authorized" or "chatpass_v2_invalid_authorization_context" =>
                ChatErrorCode.PermissionDenied,
            "model_not_found" => ChatErrorCode.ModelNotFound,
            "insufficient_quota" or "credit_balance_exhausted" or "billing_hard_limit_reached" or "billing_not_active"
                or "spend_limit_reached" => ChatErrorCode.InsufficientQuota,
            "rate_limit_exceeded" or "rate_limit_error" => ChatErrorCode.RateLimit,
            "server_error" or "overloaded" or "subscription_sharing_user_unavailable" => ChatErrorCode.ProviderUnavailable,
            "timeout" => ChatErrorCode.ProviderTimeout,
            "content_filter" => ChatErrorCode.Refusal,
            _ => status switch
            {
                HttpStatusCode.Unauthorized => ChatErrorCode.AuthenticationRequired,
                HttpStatusCode.Forbidden => ChatErrorCode.PermissionDenied,
                HttpStatusCode.NotFound => ChatErrorCode.ModelNotFound,
                HttpStatusCode.TooManyRequests => ChatErrorCode.RateLimit,
                HttpStatusCode.RequestTimeout or HttpStatusCode.GatewayTimeout => ChatErrorCode.ProviderTimeout,
                >= HttpStatusCode.InternalServerError => ChatErrorCode.ProviderUnavailable,
                null when type is null => ChatErrorCode.NetworkError,
                _ => ChatErrorCode.InvalidProviderResponse
            }
        };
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
