namespace AICore.LLMClients.Clients.OpenAI;

public sealed class OpenAiClient(HttpClient httpClient, LlmConnectionOptions configuration, ChatGptAuthentication authentication,
    ILogger<OpenAiClient> logger) : ILLMClient
{
    private const int MaxResponseCharacters = 128 * 1024;
    private static readonly TimeSpan ModelDiscoveryTimeout = TimeSpan.FromSeconds(30);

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
            var text = await ReadResponseAsync(stream, deadline.Token);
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
        var catalog = await response.Content.ReadFromJsonAsync<ChatGptModelCatalog>(deadline.Token)
            ?? throw new JsonException("OpenAI returned an empty model catalog.");

        return (catalog.Models ?? throw new JsonException("OpenAI returned an invalid model catalog."))
            .Where(model => model?.Visibility == "list" && !string.IsNullOrWhiteSpace(model.Slug))
            .Select(model => model.ToDto()).ToArray();
    }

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
        await foreach (var item in SseParser.Create(stream).EnumerateAsync(cancellationToken))
        {
            if (item.Data == "[DONE]")
            {
                break;
            }

            var update = JsonSerializer.Deserialize<OpenAiStreamEvent>(item.Data, JsonSerializerOptions.Web);
            switch (update?.Type ?? item.EventType)
            {
                case "response.output_text.delta":
                case "response.refusal.delta":
                    if (update?.Delta is { } delta)
                    {
                        if (delta.Length > MaxResponseCharacters - answer.Length)
                        {
                            throw new InvalidDataException("The OpenAI response exceeded the supported text size.");
                        }

                        answer.Append(delta);
                    }
                    break;
                case "response.completed":
                    var text = answer.ToString();
                    return string.IsNullOrWhiteSpace(text)
                        ? throw new InvalidDataException("OpenAI returned an empty response.")
                        : text;
                case "response.failed":
                case "response.incomplete":
                case "error":
                    throw new InvalidDataException("OpenAI did not complete the response.");
            }
        }

        throw new InvalidDataException("The OpenAI stream ended before the response completed.");
    }
}
