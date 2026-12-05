using IACore.LLMClients.Clients.Ollama.Mappers;
using IACore.LLMClients.Clients.Ollama.Models;

namespace IACore.LLMClients.Clients.Ollama;

public sealed class OllamaClient(HttpClient httpClient, LlmConnectionConfiguration configuration) : ILLMClient
{
    public async Task<LlmResponseDto> ChatAsync(LlmRequestDto request, CancellationToken cancellationToken)
    {
        var payload = request.ToModel(configuration);

        using var response = await httpClient.PostAsJsonAsync("api/chat", payload, cancellationToken);
        response.EnsureSuccessStatusCode();

        var result = await response.Content.ReadFromJsonAsync<OllamaChatResponse>(cancellationToken);
        var answer = result.ToDto();
        if (answer is null || string.IsNullOrWhiteSpace(answer.Text))
        {
            throw new InvalidOperationException("Az Ollama üres választ adott.");
        }

        return answer;
    }
}
