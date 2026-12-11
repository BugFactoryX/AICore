namespace AICore.LLMClients.Clients.Ollama;

public sealed class OllamaClient(HttpClient httpClient, LlmConnectionOptions configuration, ILogger<OllamaClient> logger) : ILLMClient, IDisposable
{
    public async Task<LlmResponseDto> ChatAsync(LlmRequestDto request, CancellationToken cancellationToken)
    {
        var started = Stopwatch.GetTimestamp();
        try
        {
            using var message = new HttpRequestMessage(HttpMethod.Post, "api/chat")
            {
                Content = JsonContent.Create(request.ToModel(configuration))
            };
            if (configuration.ApiKey.Length > 0)
            {
                message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", configuration.ApiKey);
            }

            using var response = await httpClient.SendAsync(message, cancellationToken);
            response.EnsureSuccessStatusCode();
            var result = await response.Content.ReadFromJsonAsync<OllamaChatResponse>(cancellationToken);
            var answer = result is { Done: true } ? result.ToDto() : null;
            if (answer is null || string.IsNullOrWhiteSpace(answer.Text))
            {
                throw new LlmClientException(ChatErrorCode.InvalidProviderResponse, usage: answer?.Usage, modelId: answer?.ModelId);
            }

            return answer;
        }
        catch (JsonException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            throw new LlmClientException(ChatErrorCode.InvalidProviderResponse);
        }
        finally
        {
            logger.LogInformation("Ollama response operation ended after {DurationMs} ms.", Stopwatch.GetElapsedTime(started).TotalMilliseconds);
        }
    }

    public void Dispose() => httpClient.Dispose();
}
