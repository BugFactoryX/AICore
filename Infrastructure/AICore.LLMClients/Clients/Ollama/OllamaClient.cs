namespace AICore.LLMClients.Clients.Ollama;

public sealed class OllamaClient(HttpClient httpClient, LlmConnectionOptions configuration, ILogger<OllamaClient> logger) : ILLMClient, IDisposable
{
    private static readonly JsonSerializerOptions ResponseJson = new(JsonSerializerOptions.Web)
    {
        AllowDuplicateProperties = false
    };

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
                message.Headers.Authorization = new AuthenticationHeaderValue(LlmWireValues.BearerScheme, configuration.ApiKey);
            }

            using var response = await httpClient.SendAsync(message, cancellationToken);
            response.EnsureSuccessStatusCode();
            var result = await response.Content.ReadFromJsonAsync<OllamaChatResponse>(ResponseJson, cancellationToken);
            var answer = result is { Done: true } ? result.ToDto() : null;
            if (answer is null || string.IsNullOrWhiteSpace(answer.Text)
                || result?.Message?.Role is not (null or LlmWireValues.AssistantRole))
            {
                throw new LlmClientException(ChatErrorCode.InvalidProviderResponse, usage: answer?.Usage, modelId: answer?.ModelId);
            }

            return answer;
        }
        catch (OperationCanceledException exception) when (!cancellationToken.IsCancellationRequested && exception.InnerException is TimeoutException)
        {
            throw new LlmClientException(ChatErrorCode.ProviderTimeout);
        }
        catch (HttpRequestException exception)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var code = exception.HttpRequestError == HttpRequestError.ConfigurationLimitExceeded
                ? ChatErrorCode.InvalidProviderResponse : LlmHttpErrorClassifier.Classify(exception.StatusCode);
            throw new LlmClientException(code, exception.StatusCode);
        }
        catch (JsonException)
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
            logger.LogInformation("Ollama response operation ended after {DurationMs} ms.", Stopwatch.GetElapsedTime(started).TotalMilliseconds);
        }
    }

    public void Dispose() => httpClient.Dispose();
}
