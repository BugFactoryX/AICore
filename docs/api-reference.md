# API Reference

The API listens on the loopback address in `Api.BaseUrl`, which defaults to `http://127.0.0.1:5000`. The current API has no application authentication. [`AICore.Contracts`](../Common/AICore.Contracts/) defines the shared routes and DTOs used by the API, console, and benchmark client.

## REST endpoints

| Method and path | Response |
| --- | --- |
| `GET /api/health` | HTTP 200 with an empty body. Indicates API liveness. |
| `GET /api/modules/active` | An array with one `ActiveModuleDto` containing `moduleId`, `provider`, and `modelId`. |
| `GET /openapi/v1.json` | The generated OpenAPI document for the REST endpoints. |

The supplied active-module response has this shape.

```json
[
  {
    "moduleId": "ClothingSearch",
    "provider": "Ollama",
    "modelId": "qwen3:8b"
  }
]
```

## SignalR chat

Connect a SignalR client to `/hubs/chat` and invoke `Chat` with one `ChatRequestDto` argument. The argument contains a single non-blank `prompt` string.

```json
{
  "prompt": "Fekete férfi Nike pólót keresek XL méretben."
}
```

The invocation returns one `ChatResponseDto` with `text`, a nullable `errorCode`, and an optional `correlationId` UUID. Use the ID to find the request in [API diagnostics](configuration.md#api-diagnostics). On success, ordinary Clothing Search chat puts a conversation reply, formatted catalog result, or clarification message in `text` and sets `errorCode` to `null`. A chat request carries one prompt, with no conversation history in the contract.

When Clothing Search is active, a prompt beginning with `/extract ` uses the same invocation and response envelope. The `text` field then contains a JSON-encoded [`ExtractionResponseDto`](../Common/AICore.Contracts/Models/Extraction/ExtractionResponseDto.cs) with `version`, `conditions`, `matchedIds`, and `issues`. Each issue has a string `code` on the wire and a typed [`ExtractionIssueCode`](../Common/AICore.Contracts/Models/Extraction/ExtractionIssueCode.cs) representation in C#. See [Clothing Search](ai/modules.md#clothing-search) for the application behavior.

The [console client](../Tools/AICore.Console/Clients/ChatHubClient.cs) shows a .NET invocation. The [benchmark client](../Tools/AICore.Benchmark/Clients/BenchmarkApiClient.cs) uses the same invocation with SignalR over WebSockets.

## Errors and cancellation

The hub returns an empty `text` and one of the following numeric `errorCode` values for failures it handles.

| Value | Code | When returned |
| --- | --- | --- |
| `1` | `InvalidPrompt` | The request is null, its prompt is blank, or Clothing Search receives blank input or input over 2,048 characters after removing any `/extract ` prefix. |
| `2` | `ProviderTimeout` | An upstream operation such as model inference or Elasticsearch search times out while the hub connection remains open. |
| `3` | `RequestFailed` | The hub catches an HTTP, JSON, I/O, access, or invalid operation error. |

When a console invocation is cancelled, the client stops its SignalR connection. The hub propagates `Context.ConnectionAborted` through the application and module to the provider request. A disconnect can prevent a reply from reaching the caller.
