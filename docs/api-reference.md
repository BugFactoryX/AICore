# API Reference

The API listens on the loopback address in `Api.BaseUrl`, which defaults to `http://127.0.0.1:5000`. The current API has no application authentication. [`IACore.Contracts`](../Common/IACore.Contracts/) defines the shared routes and DTOs used by the API, console, and benchmark client.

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

The invocation returns one `ChatResponseDto` with `text` and a nullable `errorCode`. On success, `text` contains the model's reply and `errorCode` is `null`. The caller handles the result of its invocation. A chat request carries one prompt, with no conversation history in the contract.

The [console client](../Tools/IACore.Console/Clients/ChatHubClient.cs) shows a .NET invocation. The [benchmark client](../Tools/IACore.Benchmark/Clients/BenchmarkApiClient.cs) uses the same invocation with SignalR over WebSockets.

## Errors and cancellation

The hub returns an empty `text` and one of the following numeric `errorCode` values for failures it handles.

| Value | Code | When returned |
| --- | --- | --- |
| `1` | `InvalidPrompt` | The request is null or its prompt is blank. |
| `2` | `ProviderTimeout` | A provider operation is cancelled while the hub connection remains open. |
| `3` | `RequestFailed` | The hub catches an HTTP, JSON, I/O, access, or invalid operation error. |

When a console invocation is cancelled, the client stops its SignalR connection. The hub propagates `Context.ConnectionAborted` through the application and module to the provider request. A disconnect can prevent a reply from reaching the caller.
