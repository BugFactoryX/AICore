# LLM Providers

Modules call [`ILLMClient`](../../Application/AICore.Modules/Abstractions/ILLMClient.cs) with a system prompt and a user prompt. The API resolves the selected connection and registers the provider adapter. Provider payloads and authentication components live in [Infrastructure](../../Infrastructure/AICore.LLMClients/).

## Ollama

[`OllamaClient`](../../Infrastructure/AICore.LLMClients/Clients/Ollama/OllamaClient.cs) sends system and user messages to Ollama's [`POST /api/chat`](https://docs.ollama.com/api/chat) endpoint. The adapter requests a single response with thinking disabled, maps `Temperature` to `temperature` and `MaxTokens` to `num_predict`, and extracts `message.content`. The connection's `TimeoutSeconds` sets the HTTP client timeout.

The [Quick Start](../../README.md#quick-start) uses an unauthenticated local Ollama server and `qwen3:8b`. For direct Ollama Cloud access, use `https://ollama.com/` as the base endpoint and configure an API key. The adapter sends the key as an HTTP Bearer credential. See [Ollama authentication](https://docs.ollama.com/api/authentication).

## OpenAI / ChatGPT

[`OpenAiClient`](../../Infrastructure/AICore.LLMClients/Clients/OpenAI/OpenAiClient.cs) sends the configured `ModelId` to the Responses API and reads streamed events into a single text result. To use an OpenAI API key, set `UseChatGPT` to `false` and supply the key through the [local configuration override](../configuration.md#active-module-and-model-connection). A compatible endpoint that accepts unauthenticated requests may be used with an empty key. The public OpenAI API requires credentials. See the [OpenAI API authentication reference](https://developers.openai.com/api/reference/overview/#authentication).

The supplied OpenAI connection is disabled. To use an eligible ChatGPT plan for chat or model discovery, enable that connection, keep `UseChatGPT` set to `true` and the API key empty, and select it in `active-modules.json`. Build the API to copy the updated JSON. Sign-in and sign-out manage the local session independently of the connection selection. Use the same OS user for the API and the following local commands.

```powershell
dotnet run --project Presentation/AICore.API -c Release --no-build -- --chatgpt-login
dotnet run --project Presentation/AICore.API -c Release --no-build -- --chatgpt-models
dotnet run --project Presentation/AICore.API -c Release --no-build -- --chatgpt-logout
```

Sign-in opens the default browser and receives the OAuth callback on loopback. Run sign-in with `--consent` to request plan permission again, or with `--different-account` after signing out to choose a different account. Model listing displays the account's model IDs and names. Put the desired model ID in the connection and restart the API before chatting. The Spectre.Console client uses the selected provider through its existing API connection.

The [OAuth components](../../Infrastructure/AICore.LLMClients/Clients/OpenAI/ChatGptAuthentication.cs) refresh expiring access tokens and keep session state in `IACore/ChatGPT` under the current user's local application data. The [session store](../../Infrastructure/AICore.LLMClients/Clients/OpenAI/ChatGptSessionStore.cs) requires an absolute directory and uses DPAPI on Windows and private file permissions on Unix. A request using a ChatGPT plan goes to the official OpenAI Responses endpoint with storage disabled and streaming enabled. See [Sign in with ChatGPT](https://developers.openai.com/siwc/token-sharing-open-source) and the [current request limits](https://developers.openai.com/siwc/token-sharing-open-source/preview-limitations).
