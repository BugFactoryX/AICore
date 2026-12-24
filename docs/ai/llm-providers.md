# LLM Providers

Modules send one `LlmRequestDto` with a system prompt and a user prompt and await one `LlmResponseDto` with text. The API composition root binds active modules to their LLM connections and registers HTTP transports. Infrastructure selects and constructs the provider adapter. [ILLMClient](../../Application/AICore.Modules/Abstractions/ILLMClient.cs) · [Request](../../Application/AICore.Modules/Models/LlmRequestDto.cs) · [Response](../../Application/AICore.Modules/Models/LlmResponseDto.cs)

## Component inventory

| Component and owner | Contract and creation | Callers and dependencies |
| --- | --- | --- |
| [`ILLMClient` · Modules](../../Application/AICore.Modules/Abstractions/ILLMClient.cs) | Provider-independent asynchronous contract. The API resolves a singleton per active module through the factory. | `ClothingExtraction` dispatches through `LlmCallExecutor`. The typed request includes the system and user prompts and can include session history and token limits. The typed response carries text and optional reported model and usage. `OpenAiClient` and `OllamaClient` implement the contract. |
| [`LLMClientFactory` · LLMClients](../../Infrastructure/AICore.LLMClients/Clients/LLMClientFactory.cs) | Concrete transient service registered by the API. Constructs adapters with `ActivatorUtilities`. | Resolves `IOptionsMonitor<List<LlmConnectionOptions>>` and named `HttpClient` instances. Module registration and the model CLI call `Resolve`. Active-module metadata and HTTP registration callbacks use the connection settings. |
| [`LlmConnectionOptions` · LLMClients](../../Infrastructure/AICore.LLMClients/Configurations/LlmConnectionOptions.cs) and [`LlmConnectionValidation`](../../Infrastructure/AICore.LLMClients/Configurations/LlmConnectionValidation.cs) | Typed Options items and static validation. The API binds and validates the list using the Options pipeline. | The factory and provider clients consume the settings. The validator checks providers, endpoints, model, authentication, and generation parameters. |
| [`OpenAiClient` · LLMClients](../../Infrastructure/AICore.LLMClients/Clients/OpenAI/OpenAiClient.cs) | Implements `ILLMClient` and exposes ChatGPT catalog discovery to backend administration. Created per factory resolution. | Takes a named `HttpClient`, one connection's options, `ChatGptAuthentication`, and a logger. Calls the OpenAI mapper, authentication when needed, and the HTTP and SSE APIs. |
| [`OllamaClient` · LLMClients](../../Infrastructure/AICore.LLMClients/Clients/Ollama/OllamaClient.cs) | Implements `ILLMClient`. Created per factory resolution. | Takes a named `HttpClient`, one connection's options, and a logger. Uses the Ollama mapper and HTTP JSON APIs. |
| [`ChatGptAuthentication` · LLMClients](../../Infrastructure/AICore.LLMClients/Clients/OpenAI/ChatGptAuthentication.cs) | Concrete typed HTTP client registered as transient. The API passes the configured session directory to its constructor. | The OpenAI client requests an access token in plan mode. The API administrative commands handle sign-in and sign-out. Authentication uses OpenID discovery, the loopback callback, token exchange and revocation, and session persistence. |
| [`ChatGptLoopback` · LLMClients](../../Infrastructure/AICore.LLMClients/Clients/OpenAI/Authentication/ChatGptLoopback.cs) | Internal `IDisposable` listener created per authorization attempt with an ephemeral loopback port. | Authentication provides the OAuth state and consumes the typed callback result. The listener bounds header size and read time. |
| [`ChatGptSessionStore` · LLMClients](../../Infrastructure/AICore.LLMClients/Clients/OpenAI/Authentication/ChatGptSessionStore.cs) | Internal concrete store constructed by authentication without separate DI registration. | Authentication acquires the session lock, reads the typed session, and saves changed state atomically. |
| [`ChatGptCommands` · API](../../Presentation/AICore.API/Commands/ChatGpt/ChatGptCommands.cs) | Static backend command handler called by API startup. | Resolves authentication for login and logout. Uses the first active ChatGPT OAuth connection and `OpenAiClient.ListModelsAsync` for model discovery. |

The `OpenAiMapper` and `OllamaMapper` are static extension mappers. Their adapters construct typed provider requests and read typed Responses SSE events, ChatGPT catalog entries, or Ollama chat responses. These protocol types have no DI registrations. [OpenAI mapper](../../Infrastructure/AICore.LLMClients/Clients/OpenAI/Mappers/OpenAiMapper.cs) · [OpenAI protocol models](../../Infrastructure/AICore.LLMClients/Clients/OpenAI/Models/) · [Ollama mapper](../../Infrastructure/AICore.LLMClients/Clients/Ollama/Mappers/OllamaMapper.cs) · [Ollama models](../../Infrastructure/AICore.LLMClients/Clients/Ollama/Models/)

The OAuth implementation models represent discovery metadata, browser callbacks, form requests for authorization-code exchange, refresh and revocation, token responses, and the stored registration and credentials. `ChatGptAccountMapper` projects the account metadata. The commands receive typed account or sign-out results and localized authentication failures, and the model command receives IDs and display names. [OAuth implementation models](../../Infrastructure/AICore.LLMClients/Clients/OpenAI/Authentication/Models/) · [Account mapper](../../Infrastructure/AICore.LLMClients/Clients/OpenAI/Authentication/Mappers/ChatGptAccountMapper.cs) · [Authentication exception](../../Infrastructure/AICore.LLMClients/Clients/OpenAI/ChatGptAuthenticationException.cs)

## Connection resolution

```mermaid
flowchart TD
    Files["Backend JSON and local credential override"] --> Options["Validate typed connection and module Options"]
    Options --> Active["Each module selects a ConnectionId"]
    Active --> Metadata["REST reads provider and model metadata"]
    Active --> Factory["Infrastructure factory resolves the ID"]
    Factory --> Missing{"Connection and supported provider"}
    Missing -->|Invalid| Failure["Report configuration or resolution error"]
    Missing -->|Valid| Transport["Create the named HttpClient for this connection"]
    Transport --> Choice{"Provider"}
    Choice -->|OpenAI| OpenAI["Create OpenAiClient"]
    Choice -->|Ollama| Ollama["Create OllamaClient"]
    OpenAI --> Module["Singleton ILLMClient for the active module"]
    Ollama --> Module
```

1. The API loads the two backend JSON files, checks their exact shape and duplicate properties, and binds `ActiveModulesOptions` and the list of `LlmConnectionOptions`. It loads API keys from the protected local file by connection ID and applies any environment overrides. Startup rejects duplicate IDs, missing module or connection selections, and unsupported providers. The models command reads the corresponding Options even though it runs without starting the web host. [ChatConfiguration](../../Presentation/AICore.API/Startup/ChatConfiguration.cs) · [Connection configuration](../configuration.md#active-module-and-model-connection)
2. The factory looks up `ConnectionId` using ordinal case-insensitive comparison. The API registers each named transport using the same normalized ID as the factory. The factory applies the configured endpoint and selects the implementation using the validated provider. Each adapter takes its model from the connection's `ModelId`. An unknown ID or unsupported provider fails resolution. [LLMClientFactory](../../Infrastructure/AICore.LLMClients/Clients/LLMClientFactory.cs) · [LlmClientRegistration](../../Presentation/AICore.API/DependencyInjection/LlmClientRegistration.cs)
3. The API creates an adapter per active module during startup. The host tracks disposal of clients, and each named HTTP transport renews pooled connections after two minutes. Provider calls dispose their request, response, and streams. The host disables redirects, cookies, and automatic client logging, and bypasses the system proxy for loopback model connections. The OpenAI adapter owns a linked generation deadline across SSE. The Ollama named transport uses the configured `HttpClient.Timeout` and a 512 KiB response buffer limit. [Client registration](../../Presentation/AICore.API/DependencyInjection/LlmClientRegistration.cs)

The same provider can have several connection IDs with different models, endpoints, or authentication settings. Each active module keeps its own binding from `ActiveModules.Chat`. API-key overrides are isolated by connection ID. ChatGPT OAuth connections use the shared local account session. Change the configuration and restart the API to switch bindings. [Orchestration](orchestration.md) · [Module registration](../../Presentation/AICore.API/DependencyInjection/ServiceRegistration.cs)

## OpenAI

OpenAI connections default to `https://api.openai.com/v1/` and a 300-second deadline. Choose `OpenAI` for the supplied API-key connection or `OpenAIChatGPT` for the default ChatGPT OAuth connection. [Provider selection](../configuration.md#active-module-and-model-connection)

The adapter sends `POST responses` relative to the configured endpoint. `ModelId` maps to `model`, and the system prompt maps to `instructions`. The input list contains any prepared history followed by the current user message. The request uses `store: false` and `stream: true`. API-key mode sends a Bearer key and uses optional `temperature` and `max_output_tokens`, with the prepared session limit taking precedence over the connection's generation limit. Field support depends on the selected model. A compatible endpoint can accept an unauthenticated request when both credentials are unset. The public OpenAI API documents API-key and workload-identity authentication. AICore implements API keys and a separate ChatGPT plan OAuth mode. [OpenAiMapper](../../Infrastructure/AICore.LLMClients/Clients/OpenAI/Mappers/OpenAiMapper.cs) · [OpenAI API authentication](https://developers.openai.com/api/reference/overview/#authentication) · [Create a model response](https://developers.openai.com/api/reference/resources/responses/methods/create)

The adapter consumes server-sent events incrementally. It validates UTF-8, event sequence, the text item and content slot, and terminal response status. It caps the stream at 4 MiB and text at 128 Ki characters. A successful result requires a valid `response.completed`. Refusal is a distinct typed outcome. The HTTP adapter reads at most 16 KiB of a provider error envelope and maps the machine code and HTTP status to [chat error codes](../api-reference.md#errors-and-cancellation). Diagnostics record elapsed time and safe error categories. The linked deadline covers token acquisition, HTTP, and SSE, subject to bounded OAuth finalization. [OpenAiClient](../../Infrastructure/AICore.LLMClients/Clients/OpenAI/OpenAiClient.cs) · [Responses streaming events](https://developers.openai.com/api/reference/resources/responses/streaming-events)

Stateful chat rebuilds bounded context from local history for each request. When available, the provider's final response supplies the reported model and token counts for the session ledger. Clothing Search requests JSON through its application prompt and validates the returned text before dispatching to its application-owned search plugin. [Session lifecycle](../architecture.md#local-session-lifecycle) · [Clothing Search](modules.md#clothing-search) · [OpenAI mapper](../../Infrastructure/AICore.LLMClients/Clients/OpenAI/Mappers/OpenAiMapper.cs)

### ChatGPT OAuth

`UseChatGPT` requires the official `https://api.openai.com/v1/` base endpoint and an empty API-key override. AICore leaves `temperature` and `max_output_tokens` out of the OAuth payload. Sign in with ChatGPT provides identity and an optional permission for eligible requests to use the signed-in account's plan. The access token is sent to the documented Responses endpoint as a Bearer credential. Availability and limits depend on the account, workspace, model, and plan. [Sign in with ChatGPT](https://developers.openai.com/siwc/token-sharing-open-source) · [Models and inference](https://developers.openai.com/siwc/token-sharing-open-source/models-and-inference)

```mermaid
flowchart TD
    Login["Explicit sign-in or consent command"] --> Authorize["Browser authorization with PKCE, state and nonce"]
    Authorize --> Callback["Validate loopback callback and issued client ID"]
    Callback --> Exchange["Exchange code and validate identity and scopes"]
    Exchange --> Store["Save registration and authorized credentials locally"]
    Chat["Model discovery or generation"] --> Read["Read current session under the file lock"]
    Read --> Fresh{"Access token valid for over a minute"}
    Fresh -->|Yes| Api["Use token at the official OpenAI endpoint"]
    Fresh -->|No| Refresh["Refresh in a bounded exchange"]
    Refresh -->|Success| Save["Read and atomically save with a separate deadline"]
    Save --> Api
    Refresh -->|Invalid grant or permission lost| Expired["Clear credentials and report session expiration"]
    Logout["Explicit sign-out"] --> Revoke["Attempt revocation and clear local credentials"]
    Revoke --> Switch["Sign in with a different account if requested"]
```

The authorization flow opens the default browser. The callback requires a single matching Host header, the expected state and exactly one authorization code or error. Duplicate parameters are rejected before token exchange. The discovery and token readers reject duplicate JSON fields. [OAuth protocol](../../Infrastructure/AICore.LLMClients/Clients/OpenAI/Authentication/ChatGptOAuthProtocol.cs) It validates OpenID discovery URLs, loopback state, PKCE exchange and ID token signature, issuer, audience, and nonce. The store keeps the host ID, pending client ID, and verified registration as separate data. It grants model access when the required scopes are present. Sign-in bounds its attempts and authorization time. The caller controls discovery and admission to refresh. Once the rotating-token request starts, a 30-second independent deadline covers the exchange through the response headers. A separate ten-second deadline covers reading and atomically saving the refreshed credentials. The caller's cancellation is applied after that finalization. A revoked or unpermitted session requires sign-in or consent again. [Authentication implementation](../../Infrastructure/AICore.LLMClients/Clients/OpenAI/ChatGptAuthentication.cs) · [OpenAI error recovery](https://developers.openai.com/siwc/token-sharing-open-source/errors-and-recovery)

AICore supports one stored active account per OS user in the `ChatGPT` subdirectory of the [local data root](../configuration.md#local-data-directory). The file uses current-user DPAPI on Windows or owner-only permissions on Unix. The store uses a cross-process file lock and atomic replacement. It validates the local path and private permissions, checks the registration, credential fields and plan scopes before use, and rejects malformed or ambiguous session data without exposing its contents. Run the API and sign-in commands as the same OS user. Sign-out attempts revocation at most twice and clears local credentials. To use a different account, sign out and then sign in with `--different-account`. Use `--chatgpt-login --consent` when plan access needs explicit consent. [Session store](../../Infrastructure/AICore.LLMClients/Clients/OpenAI/Authentication/ChatGptSessionStore.cs) · [OAuth Quick Start](../../README.md#chatgpt-oauth-quick-start)

### Model discovery

`--chatgpt-models` uses the active OpenAI OAuth connection and calls `GET /v1/models` with the selected account's token, with a separate 30-second deadline and a 1 MiB JSON response limit. It takes entries from `models` with `visibility: list` and a nonblank `slug`, keeps the service order, and displays the slug if `display_name` is blank. The command reports account availability at query time. It does not change `ModelId` or guarantee that a later inference request will succeed. AICore has no API-key model catalog implementation. [Model command](../../Presentation/AICore.API/Commands/ChatGpt/ChatGptCommands.cs) · [ChatGPT plan catalog](https://developers.openai.com/siwc/token-sharing-open-source/models-and-inference)

## Ollama

Ollama connections default to `http://localhost:11434` and a 300-second deadline. The supplied connection uses `qwen3:8b`. [Provider selection](../configuration.md#active-module-and-model-connection)

The adapter sends native `POST /api/chat` with the system prompt, the prepared history if present, and the current user message. It sets `stream: false` and `think: false`, maps `Temperature` to `options.temperature`, and uses the prepared output allowance or configured `MaxTokens` for `options.num_predict`. For a stateful call it passes the context limit as `options.num_ctx`. The response maps `message.content` and any reported model and usage into `LlmResponseDto`. Caller cancellation reaches the HTTP request and JSON read. The adapter rejects malformed, duplicate-property, missing, blank, or explicitly non-assistant responses. Both providers use the same HTTP status classification for transport failures, with OpenAI's additional machine-code mapping. HTTP 401, 403, 404, 429, 408 and 504 map to the corresponding existing chat error codes. [Ollama client](../../Infrastructure/AICore.LLMClients/Clients/Ollama/OllamaClient.cs) · [Chat errors](../api-reference.md#errors-and-cancellation)

The local mode uses no authorization header. A configured API key becomes a Bearer credential. Direct Ollama Cloud uses the `https://ollama.com/` base endpoint. See the Ollama Quick Start when running the local server. [Ollama authentication](https://docs.ollama.com/api/authentication) · [Ollama Quick Start](../../README.md#quick-start)

## Provider capabilities in AICore

| Capability | OpenAI | Ollama |
| --- | --- | --- |
| Authentication | Bearer API key, ChatGPT plan OAuth, or no header for a compatible custom endpoint | Bearer API key or no header |
| ChatGPT OAuth | Browser sign-in, local session, refresh, scoped access, and sign-out | Unavailable |
| API key | Per-connection override | Per-connection override |
| Model discovery | ChatGPT plan catalog through API CLI | Unavailable |
| Structured output | Prompt-driven JSON with application validation | Prompt-driven JSON with application validation |
| Provider tool calling and native response schemas | Unsupported | Unsupported |
| Session context | Prepared user/assistant input from local history | Prepared user/assistant messages from local history |
| Reported usage | Optional input, output, total, cache details, and reasoning token counts from the response | Optional prompt, completion, and cached input counts from the response |
| Module-level Thinking setting | Unavailable | Unavailable. The adapter sends `think: false`. |
| Streaming | Internal HTTP SSE, delivered to the caller as one text result | Buffer one JSON response |
| Cancellation | Caller token plus linked deadline through OAuth, HTTP and SSE | Caller token through HTTP and JSON |
| Completion and timeout | Valid SSE completion, configured generation deadline, and separate discovery and OAuth deadlines | Explicit `done: true`, configured HTTP timeout, and capped response buffering |
| Retry | No generation retry. Sign-in and revocation have bounded attempts. | No generation retry |
| Error handling | HTTP status, invalid SSE and incomplete or empty response errors | HTTP status, malformed or empty response errors |
| Multiple connections | Independent per active module | Independent per active module |
| Multiple models | One configured model per connection | One configured model per connection |
| DI lifetime | Singleton per active module with a pooled named HTTP transport | Singleton per active module with a pooled named HTTP transport |
| Runtime availability | Default connection in the supplied backend configuration. Depends on credentials, eligibility and provider availability. | Alternate connection. Requires a reachable Ollama server or compatible endpoint. |
