# LLM Providers

Modules call [`ILLMClient`](../../Application/IACore.Modules/Abstractions/ILLMClient.cs) with a system prompt and a user prompt. The API resolves the selected connection and registers the provider adapter. Provider payloads and authentication components live in [Infrastructure](../../Infrastructure/IACore.LLMClients/).

## Ollama

[`OllamaClient`](../../Infrastructure/IACore.LLMClients/Clients/Ollama/OllamaClient.cs) is the API's registered adapter. It sends system and user messages to Ollama's [`POST /api/chat`](https://docs.ollama.com/api/chat) endpoint. The adapter requests a single response with thinking disabled, maps `Temperature` to `temperature` and `MaxTokens` to `num_predict`, and extracts `message.content`. The connection's `TimeoutSeconds` sets the HTTP client timeout.

The API requires `AuthenticationType` to be `None` for an enabled Ollama connection. The [Quick Start](../../README.md#quick-start) uses a local Ollama server and `qwen3:8b`. See [runtime configuration](../configuration.md#active-module-and-model-connection) for changing the model or endpoint.

## OpenAI / ChatGPT

[`OpenAiClient`](../../Infrastructure/IACore.LLMClients/Clients/OpenAI/OpenAiClient.cs) contains a Responses adapter that reads streamed events into a single text result, plus model-listing code. The same Infrastructure project contains [ChatGPT OAuth](../../Infrastructure/IACore.LLMClients/Clients/OpenAI/ChatGptAuthentication.cs) and [local session storage](../../Infrastructure/IACore.LLMClients/Clients/OpenAI/ChatGptSessionStore.cs).

The shipped OpenAI connection is disabled, and the API's startup validation rejects any enabled OpenAI connection. These Infrastructure components are therefore unavailable through the shipped API and console.
