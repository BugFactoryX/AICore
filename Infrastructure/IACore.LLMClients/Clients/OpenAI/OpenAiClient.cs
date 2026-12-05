using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http.Headers;
using System.Net.ServerSentEvents;
using System.Text;
using System.Text.Json;
using IACore.LLMClients.Clients.OpenAI.Mappers;
using IACore.LLMClients.Clients.OpenAI.Models;

namespace IACore.LLMClients.Clients.OpenAI;

public sealed class OpenAiClient(HttpClient httpClient, LlmConnectionConfiguration configuration, ChatGptAuthentication authentication) : ILLMClient
{
    public static bool IsPlanEndpoint(Uri? endpoint)
    {
        return endpoint is { IsAbsoluteUri: true }
            && (endpoint.AbsoluteUri == ChatGptAuthentication.Resource || endpoint.AbsoluteUri == ChatGptAuthentication.Resource + "/");
    }

    public async Task<LlmResponseDto> ChatAsync(LlmRequestDto request, CancellationToken cancellationToken)
    {
        using var requestTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        requestTimeout.CancelAfter(TimeSpan.FromMinutes(5));

        using var message = new HttpRequestMessage(HttpMethod.Post, "responses")
        {
            Content = JsonContent.Create(new OpenAiChatRequest(configuration.ModelId, request.SystemPrompt,
                [new OpenAiInputMessage("user", request.UserPrompt)], Store: false, Stream: true))
        };
        message.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));

        using var response = await SendAsync(message, requestTimeout.Token);
        using var stream = await response.Content.ReadAsStreamAsync(requestTimeout.Token);
        var answer = new StringBuilder();

        await foreach (var item in SseParser.Create(stream).EnumerateAsync(requestTimeout.Token))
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
                    answer.Append(update?.Delta);
                    break;
                case "response.completed":
                    var text = answer.ToString();
                    if (string.IsNullOrWhiteSpace(text))
                    {
                        throw new InvalidOperationException("Az OpenAI üres választ adott.");
                    }

                    return new LlmResponseDto(text);
                case "response.failed":
                case "response.incomplete":
                case "error":
                    throw new InvalidOperationException("Az OpenAI nem tudta befejezni a választ.");
            }
        }

        throw new InvalidOperationException("Az OpenAI adatfolyama a válasz befejezése előtt megszakadt.");
    }

    public async Task<IReadOnlyList<ChatGptModelDto>> ListModelsAsync(CancellationToken cancellationToken)
    {
        using var requestTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        requestTimeout.CancelAfter(TimeSpan.FromSeconds(30));
        using var message = new HttpRequestMessage(HttpMethod.Get, "models");
        using var response = await SendAsync(message, requestTimeout.Token);
        var catalog = await response.Content.ReadFromJsonAsync<ChatGptModelCatalog>(requestTimeout.Token);
        if (catalog?.Models is null)
        {
            throw new InvalidOperationException("Az OpenAI érvénytelen modellkatalógust adott vissza.");
        }

        return catalog.Models
            .Where(model => model?.Visibility == "list" && !string.IsNullOrWhiteSpace(model.Slug))
            .Select(model => model.ToDto())
            .ToArray();
    }

    private async Task<HttpResponseMessage> SendAsync(HttpRequestMessage message, CancellationToken cancellationToken)
    {
        if (!IsPlanEndpoint(httpClient.BaseAddress))
        {
            throw new InvalidOperationException("A ChatGPT-csomag kizárólag a hivatalos OpenAI API-végponton használható.");
        }

        var token = await authentication.GetAccessTokenAsync(cancellationToken);
        message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        var response = await httpClient.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        if (response.IsSuccessStatusCode)
        {
            return response;
        }

        using (response)
        {
            throw await CreateHttpErrorAsync(response, cancellationToken);
        }
    }

    private static async Task<HttpRequestException> CreateHttpErrorAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        OpenAiErrorResponse? error = null;
        try
        {
            await response.Content.LoadIntoBufferAsync(64 * 1024, cancellationToken);
            error = await response.Content.ReadFromJsonAsync<OpenAiErrorResponse>(cancellationToken);
        }
        catch (Exception exception) when (exception is HttpRequestException or JsonException)
        {
            // Some API errors only carry a status code.
        }

        var code = SafeIdentifier(error?.Error?.Code);
        var parameter = SafeIdentifier(error?.Error?.Param);
        var requestId = response.Headers.TryGetValues("x-request-id", out var requestIds) ? SafeIdentifier(requestIds.FirstOrDefault()) : null;
        var hint = code switch
        {
            "subscription_sharing_user_not_eligible" => "Ehhez a fiókhoz vagy munkaterülethez nem érhető el a ChatGPT-csomag használata.",
            "subscription_sharing_usage_limit_exceeded" => "Elérted a használati korlátot. https://chatgpt.com/settings/usage",
            _ when response.StatusCode == HttpStatusCode.Unauthorized => "Jelentkezz ki, majd kapcsold újra a ChatGPT-fiókot.",
            _ when response.StatusCode == HttpStatusCode.Forbidden => "Ellenőrizd a kiválasztott fiókot és a hozzáférési engedélyeit.",
            _ when response.StatusCode == HttpStatusCode.NotFound => "Ellenőrizd az elérhető modelleket és az llm-connections.json beállítását.",
            _ => string.Empty
        };
        var diagnostics = string.Join(", ", new[] { code, parameter, requestId }.Where(value => value is not null));
        var detail = diagnostics.Length == 0 ? string.Empty : $" ({diagnostics})";
        return new HttpRequestException($"OpenAI HTTP {(int)response.StatusCode}{detail}. {hint}".TrimEnd(), null, response.StatusCode);
    }

    private static string? SafeIdentifier(string? value)
    {
        return value is { Length: > 0 and <= 128 }
            && value.All(character => char.IsAsciiLetterOrDigit(character) || character is '_' or '-' or '.')
            ? value
            : null;
    }
}
