# API Reference

The API listens on the loopback address in `Api.BaseUrl`, which defaults to `http://127.0.0.1:5000`. The current API has no application authentication. [`AICore.Contracts`](../Common/AICore.Contracts/) defines the shared routes and DTOs used by the API, console, and benchmark client.

## REST endpoints

| Method and path | Response |
| --- | --- |
| `GET /api/health` | HTTP 200 with an empty body. Indicates API liveness. |
| `GET /api/modules/active` | An array with one `ActiveModuleDto` per active module. Each item contains `moduleId`, `provider`, `modelId`, and an optional `runtimeRevision`. |
| `GET /openapi/v1.json` | The generated OpenAPI document for the REST endpoints. |

The active-module response has this shape for the supplied OpenAI connection.

```json
[
  {
    "moduleId": "ClothingSearch",
    "provider": "OpenAI",
    "modelId": "gpt-6.1-terra"
  }
]
```

## SignalR chat

Connect a SignalR client to `/hubs/chat` and invoke `Chat` with one `ChatRequestDto` argument. Send a non-blank `prompt` string and optionally a `moduleId` from the active-module endpoint. The API uses the sole active module when `moduleId` is omitted. When several modules are active, specify one by ID. The comparison is case-insensitive.

```json
{
  "prompt": "Fekete férfi Nike pólót keresek XL méretben.",
  "moduleId": "ClothingSearch"
}
```

The invocation returns one `ChatResponseDto` with `text`, a nullable `errorCode`, an optional `correlationId` UUID, and an optional `runtimeRevision` for the execution. Use the ID to find the request in [API diagnostics](configuration.md#api-diagnostics). On success, ordinary Clothing Search chat puts application-rendered help, formatted catalog results, or a clarification in `text` and sets `errorCode` to `null`. A chat request carries one prompt.

The [runtime revision](../Common/AICore.Contracts/Models/ChatRuntimeRevisionDto.cs) describes the module, connection, provider, model, authentication mode, configured generation settings, prompt hash, and verified catalog revision. The API omits it when a complete revision is unavailable. The chat revision uses the system prompt actually sent and checks the catalog around search.

When Clothing Search is active, a prompt beginning with `/extract ` uses the same invocation and response envelope. The `text` field then contains a JSON-encoded [`ExtractionResponseDto`](../Common/AICore.Contracts/Models/Extraction/ExtractionResponseDto.cs) with `version`, `conditions`, `matchedIds`, and `issues`. Each issue has a string `code` on the wire and a typed [`ExtractionIssueCode`](../Common/AICore.Contracts/Models/Extraction/ExtractionIssueCode.cs) representation in C#. See [Clothing Search](ai/modules.md#clothing-search) for the application behavior.

The [console client](../Tools/AICore.Console/Clients/ChatHubClient.cs) shows a .NET invocation. The [benchmark client](../Tools/AICore.Benchmark/Clients/BenchmarkApiClient.cs) uses the same invocation with SignalR over WebSockets.

## Errors and cancellation

The hub returns an empty `text` and one of the following numeric `errorCode` values for failures it handles.

| Value | Code | When returned |
| --- | --- | --- |
| `1` | `InvalidPrompt` | The request is null, its prompt is blank, or Clothing Search receives blank input or input over 2,048 characters after removing any `/extract ` prefix. |
| `2` | `ProviderTimeout` | An upstream operation times out while the hub connection remains open. This includes provider HTTP 408 and 504 responses. |
| `3` | `RequestFailed` | The hub catches an HTTP, JSON, I/O, access, or invalid operation error. |
| `4` | `InvalidModule` | The module ID is blank, unknown, or omitted when several modules are active. |
| `5` | `InvalidApiKey` | The provider identifies the API key as invalid. |
| `6` | `AuthenticationRequired` | The connection needs credentials or a renewed session. |
| `7` | `PermissionDenied` | The provider refused access to the operation. |
| `8` | `ModelNotFound` | The configured model is unavailable on the connection. |
| `9` | `InsufficientQuota` | The provider reports a credit or billing restriction. |
| `10` | `RateLimit` | The provider throttles the request. |
| `11` | `ProviderUnavailable` | The provider is temporarily unavailable. |
| `12` | `InvalidProviderResponse` | The provider response is invalid or incomplete. |
| `13` | `NetworkError` | Communication with the provider failed. |
| `14` | `Refusal` | The provider declined to answer. |

When a console invocation is cancelled, the client stops its SignalR connection. The hub propagates `Context.ConnectionAborted` through the application and module to the provider request. A disconnect can prevent a reply from reaching the caller.
