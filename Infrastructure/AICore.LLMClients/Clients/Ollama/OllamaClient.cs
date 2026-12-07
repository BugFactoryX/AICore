namespace AICore.LLMClients.Clients.Ollama;

public sealed class OllamaClient(HttpClient httpClient, LlmConnectionOptions configuration) : ILLMClient
{
    public async Task<LlmResponseDto> ChatAsync(LlmRequestDto request, CancellationToken cancellationToken)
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
        var answer = result.ToDto();
        if (answer is null || string.IsNullOrWhiteSpace(answer.Text))
        {
            throw new InvalidOperationException("Ollama returned an empty response.");
        }

        return answer;
    }
}
