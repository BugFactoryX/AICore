# LLM Providers

Modules send one `LlmRequestDto` with a system prompt and a user prompt and await one `LlmResponseDto` with text. The API composition root configures the active module and registers HTTP transports. Infrastructure selects and constructs the provider adapter. [ILLMClient](../../Application/AICore.Modules/Abstractions/ILLMClient.cs) · [Request](../../Application/AICore.Modules/Models/LlmRequestDto.cs) · [Response](../../Application/AICore.Modules/Models/LlmResponseDto.cs)

## Component inventory

| Component and owner | Contract and creation | Callers and dependencies |
| --- | --- | --- |
| [`ILLMClient` · Modules](../../Application/AICore.Modules/Abstractions/ILLMClient.cs) | Provider-independent asynchronous contract. The API binds the default service as transient through the factory. | `ClothingExtraction` calls `ChatAsync` with the two prompts and the cancellation token. `OpenAiClient` and `OllamaClient` implement it. |
| [`LLMClientFactory` · LLMClients](../../Infrastructure/AICore.LLMClients/Clients/LLMClientFactory.cs) | Concrete transient service registered by the API. Constructs adapters with `ActivatorUtilities`. | Resolves `IOptionsMonitor<List<LlmConnectionOptions>>` and named `HttpClient` instances. The API default LLM binding and the model CLI call `Resolve`. Active-module metadata and HTTP registration callbacks use the connection settings. |
| [`LlmConnectionOptions` · LLMClients](../../Infrastructure/AICore.LLMClients/Configurations/LlmConnectionOptions.cs) and [`LlmConnectionValidation`](../../Infrastructure/AICore.LLMClients/Configurations/LlmConnectionValidation.cs) | Typed Options items and static validation. The API binds and validates the list using the Options pipeline. | The factory and provider clients consume the settings. The validator checks providers, endpoints, model, authentication, and generation parameters. |
| [`OpenAiClient` · LLMClients](../../Infrastructure/AICore.LLMClients/Clients/OpenAI/OpenAiClient.cs) | Implements `ILLMClient` and exposes ChatGPT catalog discovery to backend administration. Created per factory resolution. | Takes a named `HttpClient`, one connection's options, `ChatGptAuthentication`, and a logger. Calls the OpenAI mapper, authentication when needed, and the HTTP and SSE APIs. |
| [`OllamaClient` · LLMClients](../../Infrastructure/AICore.LLMClients/Clients/Ollama/OllamaClient.cs) | Implements `ILLMClient`. Created per factory resolution. | Takes a named `HttpClient`, one connection's options, and a logger. Uses the Ollama mapper and HTTP JSON APIs. |
| [`ChatGptAuthentication` · LLMClients](../../Infrastructure/AICore.LLMClients/Clients/OpenAI/ChatGptAuthentication.cs) | Concrete typed HTTP client registered as transient. Its constructor supplies the local session store and browser launcher. | The OpenAI client requests an access token in plan mode. The API administrative commands handle sign-in and sign-out. Authentication uses OpenID discovery, the loopback callback, token exchange and revocation, and session persistence. |
| [`ChatGptLoopback` · LLMClients](../../Infrastructure/AICore.LLMClients/Clients/OpenAI/ChatGptLoopback.cs) | Internal `IDisposable` listener created per authorization attempt with an ephemeral loopback port. | Authentication provides the OAuth state and consumes the typed callback result. The listener bounds header size and read time. |
| [`ChatGptSessionStore` · LLMClients](../../Infrastructure/AICore.LLMClients/Clients/OpenAI/ChatGptSessionStore.cs) | Internal concrete store constructed by authentication without separate DI registration. | Authentication acquires the session lock, reads the typed session, and saves changed state atomically. |
| [`ChatGptCommands` · API](../../Presentation/AICore.API/Commands/ChatGpt/ChatGptCommands.cs) | Static backend command handler called by API startup. | Resolves authentication for login and logout. Uses the active connection and `OpenAiClient.ListModelsAsync` for model discovery. |

The `OpenAiMapper` and `OllamaMapper` are static extension mappers. Their adapters construct typed provider requests and read typed Responses SSE events, ChatGPT catalog entries, or Ollama chat responses. These protocol types have no DI registrations. [OpenAI mapper](../../Infrastructure/AICore.LLMClients/Clients/OpenAI/Mappers/OpenAiMapper.cs) · [OpenAI protocol models](../../Infrastructure/AICore.LLMClients/Clients/OpenAI/Models/) · [Ollama mapper](../../Infrastructure/AICore.LLMClients/Clients/Ollama/Mappers/OllamaMapper.cs) · [Ollama models](../../Infrastructure/AICore.LLMClients/Clients/Ollama/Models/)

The OAuth models represent discovery metadata, browser callbacks, form requests for authorization-code exchange, refresh and revocation, token responses, and the stored registration and credentials. `ChatGptMapper` projects the account metadata. The commands receive typed account or sign-out results and localized authentication failures, and the model command receives IDs and display names. [OAuth models](../../Infrastructure/AICore.LLMClients/Clients/OpenAI/Models/) · [Account mapper](../../Infrastructure/AICore.LLMClients/Clients/OpenAI/Mappers/ChatGptMapper.cs) · [Authentication exception](../../Infrastructure/AICore.LLMClients/Clients/OpenAI/ChatGptAuthenticationException.cs)

## Connection resolution

```mermaid
flowchart TD
    Files["Backend JSON and local credential override"] --> Options["Validate typed connection and module Options"]
    Options --> Active["ActiveModules.Chat selects ConnectionId"]
    Active --> Metadata["REST reads provider and model metadata"]
    Active --> Factory["Infrastructure factory resolves the ID"]
    Factory --> Missing{"Connection and supported provider"}
    Missing -->|Invalid| Failure["Report configuration or resolution error"]
    Missing -->|Valid| Transport["Create the named HttpClient for this connection"]
    Transport --> Choice{"Provider"}
    Choice -->|OpenAI| OpenAI["Create OpenAiClient"]
    Choice -->|Ollama| Ollama["Create OllamaClient"]
    OpenAI --> Module["ILLMClient for the module"]
    Ollama --> Module
```

1. The API loads the two backend JSON files, checks their exact shape and duplicate properties, and binds `ActiveModulesOptions` and the list of `LlmConnectionOptions`. It applies the API-key override by connection ID. Startup rejects duplicate IDs, missing module or connection selections, and unsupported providers. The models command reads the corresponding Options even though it runs without starting the web host. [ChatConfiguration](../../Presentation/AICore.API/Startup/ChatConfiguration.cs) · [Connection configuration](../configuration.md#active-module-and-model-connection)
2. The factory looks up `ConnectionId` using ordinal case-insensitive comparison. The API registers each named transport using the same normalized ID as the factory. The factory applies the configured endpoint and selects the implementation using the validated provider. Each adapter takes its model from the connection's `ModelId`. An unknown ID or unsupported provider fails resolution. [LLMClientFactory](../../Infrastructure/AICore.LLMClients/Clients/LLMClientFactory.cs) · [LlmClientRegistration](../../Presentation/AICore.API/DependencyInjection/LlmClientRegistration.cs)
3. The factory creates a new adapter per resolution. `IHttpClientFactory` pools the underlying HTTP handlers per named connection. Provider calls dispose their request, response, and streams. The host disables redirects, cookies, and automatic client logging, and bypasses the system proxy for loopback model connections. The OpenAI adapter owns a linked generation deadline across SSE. The Ollama named transport uses the configured `HttpClient.Timeout` and a 512 KiB response buffer limit. [Client registration](../../Presentation/AICore.API/DependencyInjection/LlmClientRegistration.cs)

The same provider can have several connection IDs with the same or different models, endpoints, and authentication settings. One host serves the module and connection selected in `ActiveModules.Chat`. Switching the active model or module requires a configuration change and restart. Parallel model selection per invocation, multiple active chat modules with independent bindings, sequential multi-model workflows, and dynamic provider fallback are outside the current execution contract. [Orchestration](orchestration.md) · [Module registration](../../Presentation/AICore.API/DependencyInjection/ServiceRegistration.cs)

## OpenAI

The adapter sends `POST responses` relative to the configured endpoint. `ModelId` maps to `model`, the system prompt maps to `instructions`, and the user prompt becomes one `user` item in `input`. Its request has `store: false` and `stream: true`. API-key mode sends a Bearer key and includes optional `temperature` and `max_output_tokens` where configured. Field support depends on the selected model. A compatible endpoint can accept an unauthenticated request when both credentials are unset. The public OpenAI API documents API-key and workload-identity authentication. AICore implements API keys and a separate ChatGPT plan OAuth mode. [OpenAiMapper](../../Infrastructure/AICore.LLMClients/Clients/OpenAI/Mappers/OpenAiMapper.cs) · [OpenAI API authentication](https://developers.openai.com/api/reference/overview/#authentication) · [Create a model response](https://developers.openai.com/api/reference/resources/responses/methods/create)

The adapter reads HTTP response headers and consumes server-sent events incrementally. It collects text and refusal deltas, caps accumulated text at 128 Ki characters, and returns a single nonblank result after a terminal `response.completed`. Malformed JSON, provider error or incomplete events, an empty result, and a stream ending before completion fail the request. HTTP error responses are disposed and preserve their status in a safe `HttpRequestException`. Send and parsing exceptions propagate, and diagnostics record elapsed time. The linked timeout and caller cancellation apply across token acquisition, HTTP, and SSE. Chat generation has zero application-level retry attempts. [OpenAiClient](../../Infrastructure/AICore.LLMClients/Clients/OpenAI/OpenAiClient.cs) · [Responses streaming events](https://developers.openai.com/api/reference/resources/responses/streaming-events)

AICore sends no conversation history or response continuation ID. It requests JSON via the module's prompt and validates the model's text in the application. Provider-defined JSON Schema, token usage reporting, and native tool calling are outside the adapter contract. The Clothing Search plugin is an application call after intent validation. OpenAI's standard API supports Structured Outputs and tools where the selected model allows them. ChatGPT plan usage has a separately documented preview capability set, including restrictions on tools and HTTP conversation state. [Clothing Search](modules.md#clothing-search) · [Structured Outputs](https://developers.openai.com/api/docs/guides/structured-outputs) · [ChatGPT plan preview limits](https://developers.openai.com/siwc/token-sharing-open-source/preview-limitations)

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
    Fresh -->|No| Refresh["Request a token refresh"]
    Refresh -->|Success| Save["Finalize saved credentials with a bounded deadline"]
    Save --> Api
    Refresh -->|Invalid grant or permission lost| Expired["Clear credentials and report session expiration"]
    Logout["Explicit sign-out"] --> Revoke["Attempt revocation and clear local credentials"]
    Revoke --> Switch["Sign in with a different account if requested"]
```

The authorization flow opens the default browser. It validates OpenID discovery URLs, loopback state, PKCE exchange and ID token signature, issuer, audience, and nonce. The store keeps the host ID, pending client ID, and verified registration as separate data. It grants model access when the required scopes are present. Sign-in bounds its attempts and authorization time. During refresh, the caller controls discovery and the request to the server. After response headers arrive, one ten-second finalization scope reads and saves the result. A revoked or unpermitted session requires sign-in or consent again. [Authentication implementation](../../Infrastructure/AICore.LLMClients/Clients/OpenAI/ChatGptAuthentication.cs) · [OpenAI error recovery](https://developers.openai.com/siwc/token-sharing-open-source/errors-and-recovery)

AICore supports one stored active account per OS user. `IACore/ChatGPT` under local application data preserves the existing session path. The file uses current-user DPAPI on Windows or owner-only permissions on Unix. The store uses a cross-process file lock and atomic replacement. Run the API and sign-in commands as the same OS user. Sign-out attempts revocation at most twice and clears local credentials. To use a different account, sign out and then sign in with `--different-account`. Use `--chatgpt-login --consent` when plan access needs explicit consent. [Session store](../../Infrastructure/AICore.LLMClients/Clients/OpenAI/ChatGptSessionStore.cs) · [OAuth Quick Start](../../README.md#chatgpt-oauth-quick-start)

### Model discovery

`--chatgpt-models` uses the active OpenAI OAuth connection and calls `GET /v1/models` with the selected account's token, with a separate 30-second deadline. It takes entries from `models` with `visibility: list` and a nonblank `slug`, keeps the service order, and displays the slug if `display_name` is blank. The command reports account availability at query time. It does not change `ModelId` or guarantee that a later inference request will succeed. AICore has no API-key model catalog implementation. [Model command](../../Presentation/AICore.API/Commands/ChatGpt/ChatGptCommands.cs) · [ChatGPT plan catalog](https://developers.openai.com/siwc/token-sharing-open-source/models-and-inference)

## Ollama

The adapter sends a system and user message to native `POST /api/chat`. It sets `stream: false` and `think: false`, maps `Temperature` and `MaxTokens` to `options.temperature` and `options.num_predict`, and reads `message.content`. Caller cancellation reaches the HTTP request and JSON read. HTTP errors preserve status, and malformed, missing, or blank content fails. The adapter logs elapsed time and has no automatic retry, discovery, native JSON Schema, or tool execution. [OllamaClient](../../Infrastructure/AICore.LLMClients/Clients/Ollama/OllamaClient.cs) · [Ollama chat reference](https://docs.ollama.com/api/chat)

The local mode uses no authorization header. A configured API key becomes a Bearer credential. Direct Ollama Cloud uses the `https://ollama.com/` base endpoint. See the Ollama Quick Start when running the local server. [Ollama authentication](https://docs.ollama.com/api/authentication) · [Ollama Quick Start](../../README.md#quick-start)

## Provider capabilities in AICore

| Capability | OpenAI | Ollama |
| --- | --- | --- |
| Authentication | Bearer API key, ChatGPT plan OAuth, or no header for a compatible custom endpoint | Bearer API key or no header |
| ChatGPT OAuth | Browser sign-in, local session, refresh, scoped access, and sign-out | Unavailable |
| API key | Per-connection override | Per-connection override |
| Model discovery | ChatGPT plan catalog through API CLI | Unavailable |
| Structured output | Prompt-driven JSON with application validation | Prompt-driven JSON with application validation |
| Tool calling | No provider tools in the adapter | No provider tools in the adapter |
| Streaming | Internal HTTP SSE, delivered to the caller as one text result | Buffer one JSON response |
| Cancellation | Caller token plus linked deadline through OAuth, HTTP and SSE | Caller token through HTTP and JSON |
| Timeout | Configured generation deadline and separate discovery and OAuth deadlines | Configured HTTP timeout and capped response buffering |
| Retry | No generation retry. Sign-in and revocation have bounded attempts. | No generation retry |
| Error handling | HTTP status, invalid SSE and incomplete or empty response errors | HTTP status, malformed or empty response errors |
| Multiple connections | Supported in configuration, one active per host | Supported in configuration, one active per host |
| Multiple models | One configured model per connection | One configured model per connection |
| DI lifetime | Transient adapter with pooled named HTTP handlers | Transient adapter with pooled named HTTP handlers |
| Runtime availability | Default connection in the supplied backend configuration. Depends on credentials, eligibility and provider availability. | Alternate connection. Requires a reachable Ollama server or compatible endpoint. |
