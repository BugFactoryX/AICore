# API Reference

The API listens on the loopback address in `Api.BaseUrl`, which defaults to `http://127.0.0.1:5000`. The session endpoints require a local bearer credential. [`AICore.Contracts`](../Common/AICore.Contracts/) defines the shared routes and DTOs used by the API, console, and benchmark client.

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

## Session REST endpoints

Send `Authorization: Bearer <scope-key>` from loopback after [enabling session storage](configuration.md#session-storage-and-access). The host's configured scope selects the authorized key and data. Clients can also send `X-AICore-Session-Scope` with `Interactive` or `Benchmark` to require a matching scope. A disabled feature, invalid key, or mismatched scope returns HTTP 401. The session endpoints manage and read stored data. They perform no LLM calls.

| Method and path | Request and response |
| --- | --- |
| `POST /api/sessions` | Send a nonempty UUID in `requestId` and an optional `title`. Returns 201 with `Location` and a `SessionDetailDto`. Repeating the ID with the same normalized title returns 200 with the current details while the session exists. |
| `GET /api/sessions` | Optional `status` (`Active` or `Archived`), `limit`, and `cursor`. Returns `SessionListDto`, ordered by latest update and descending ID. Use the same filter when passing the returned `nextCursor`. |
| `GET /api/sessions/{sessionId}` | Returns `SessionDetailDto` with session metadata, the main history ID, a list of histories, and the model routes used. A history includes its `lastRoute` when a turn has been recorded. |
| `PATCH /api/sessions/{sessionId}` | Send `expectedVersion` and `title`, `status`, or both. Returns the current `SessionDetailDto`. The request uses `0` for active and `1` for archived. |
| `DELETE /api/sessions/{sessionId}?expectedVersion={version}` | Deletes the session and its associated histories, turns, and usage. Returns 204. |
| `GET /api/sessions/{sessionId}/histories/{historyId}/entries` | Optional `limit` and `cursor`. Returns `HistoryPageDto` starting with the latest page. Entries within each page are chronological. Use `nextCursor` for the older page. |
| `GET /api/sessions/{sessionId}/usage` | Returns `SessionUsageDto`. Pass `historyId` for a single history. Omit it for totals across the session and all its sub-histories. |
| `GET /api/sessions/{sessionId}/turns/{requestId}` | Returns `ChatTurnDetailDto` with the recorded route, timestamps, state, and response when available. `reportedInputTokens` and `estimatedInputTokens` are supplied independently when recorded in the ledger. |

Page limits range from 1 to 100 and default to 25. Titles have up to 120 characters after trimming. History and turn entries retain the original accepted text. Usage reports reported and estimated token fields independently and keeps the estimated amounts grouped by currency in millionths of a currency unit. Missing token measurements are returned as `null`. The configured local budget is returned separately.

Application errors return a typed numeric `code`. Invalid requests use HTTP 400 and code `0`. Missing records use 404 and code `1`. A duplicate request with different input, an outdated version, or a pending turn that blocks archiving or deletion uses 409 and code `2`. Writes to archived conversations use 409 and code `3`. A storage failure uses 503 and code `4`. Malformed HTTP requests can also receive ASP.NET Core validation errors.

The usage response includes `budgetedTokens` for the combined total used for admission, `reservedCallCount`, and `uncertainCallCount` when applicable. Estimates include active reservations and conservative amounts for uncertain calls. `reservedTokens` and `reservedCosts` describe outstanding holds. `unpricedCallCount` shows calls with incomplete pricing coverage. `remainingTokens` and `remainingCost` describe the applicable local limit after holds when they can be calculated. The optional `branchBudget` describes the limits for an individual history. Measured counts remain separate.

## SignalR chat

Connect a SignalR client to `/hubs/chat` and invoke `Chat` with one `ChatRequestDto` argument. Send a non-blank `prompt` string and optionally a `moduleId` from the active-module endpoint. The API uses the sole active module when `moduleId` is omitted. When several modules are active, specify one by ID. The comparison is case-insensitive.

```json
{
  "prompt": "Fekete férfi Nike pólót keresek XL méretben.",
  "moduleId": "ClothingSearch"
}
```

The invocation returns one `ChatResponseDto` with `text`, a nullable `errorCode`, an optional `correlationId` UUID, and an optional `runtimeRevision` for the execution. Use the ID to find the request in [API diagnostics](configuration.md#api-diagnostics). On success, ordinary Clothing Search chat puts application-rendered help, formatted catalog results, or a clarification in `text` and sets `errorCode` to `null`. A chat request carries one prompt.

Clothing Search attaches a runtime revision when it has a verified catalog revision. It describes the module, connection, provider, model, authentication mode, generation settings, effective system prompt hash, and catalog revision. Stateful calls can also report the applied context window and output allowance when supplied by the executor. [Runtime revision contract](../Common/AICore.Contracts/Models/ChatRuntimeRevisionDto.cs)

On the `Legacy` search profile, a prompt beginning with `/extract ` uses the same invocation and response envelope. The `text` field contains a JSON-encoded [`ExtractionResponseDto`](../Common/AICore.Contracts/Models/Extraction/ExtractionResponseDto.cs) with `version`, `conditions`, `matchedIds`, and `issues`. Each issue has a string `code` on the wire and a typed [`ExtractionIssueCode`](../Common/AICore.Contracts/Models/Extraction/ExtractionIssueCode.cs) representation in C#. [Legacy and V2 benchmark profiles](benchmarking.md#profile-and-dataset)

Successful v2 searches can include the optional `clothingSearch` result. It contains validated `criteria`, the `catalogRevision` with index UUID and sequence, a page of `products` and matching `variants`, `total`, `offset`, `pageSize`, `hasNextPage`, and `version`. The v2 `/extract` request also serializes a successful page in `text`. Validation and stale-page responses use a localized explanation and omit `clothingSearch`. [V2 contract](../Common/AICore.Contracts/Models/Clothing/ClothingSearchDto.cs) · [Advanced clothing search](ai/modules.md#advanced-clothing-search)

The optional `clothingSearchOutcome` identifies a v2 conversation, clarification, rejected criteria, unavailable page, or stale page. The Benchmark scope publishes its context and pricing policy, concrete index name, and catalog fingerprint in active-module metadata. A measured reply carries the effective prompt and the base template hash when it invoked the model. The authenticated `GET /api/sessions/{sessionId}/turns/{requestId}` response includes optional `usage` in Benchmark scope. That usage covers only the requested turn and preserves unknown provider token fields. [Benchmark execution plan](benchmarking.md#v2-profiles-and-execution-plan)

The [console client](../Tools/AICore.Console/Clients/ChatHubClient.cs) shows a .NET invocation. The [benchmark client](../Tools/AICore.Benchmark/Clients/BenchmarkApiClient.cs) uses the same invocation with SignalR over WebSockets.

### Stateful SignalR chat

When a v2 page has more results, send `/next` as a new chat request in the same authenticated session history. The backend retrieves the latest validated search for that history and rejects the continuation if its catalog revision has changed. A next-page request performs no model call. Changing the filters starts at the first page of the new search.

Create a session through REST and invoke the same `Chat` method with `sessionId` and a client-generated `requestId`. Send the session scope's bearer key in the SignalR HTTP `Authorization` header. The API applies the same loopback and scope checks as the REST endpoints, including the optional `X-AICore-Session-Scope` header. Omit the session fields to use the single-prompt contract. [Session storage and access](configuration.md#session-storage-and-access)

```json
{
  "prompt": "Ugyanez XL méretben.",
  "sessionId": "1623a241-970d-4c48-9b48-03797473d213",
  "historyId": "629bb958-e89c-4c1c-aa98-9321bb77c1f3",
  "requestId": "385c12ae-2054-4af0-b298-f25e19cf1bba"
}
```

- Omit `historyId` to start at the main history. Use the returned `turn.historyId` for the next turn in a selected branch.
- Use `branch` with `purpose: 2` and a nonempty `scopeKey` to create a task branch, or `purpose: 3` for a separate context segment. The API can also create a branch when the selected module or connection changes or an existing branch cannot admit the next call within its limits.
- The optional `turn` receipt identifies the persisted turn, resolved history, provider route, timestamps, and status. Repeating the same request ID with the original prompt, history selection, branch parameters, and effective route returns the recorded outcome or the pending state. Reusing the ID with different inputs returns a conflict. If the route changes, the REST turn endpoint provides the original outcome and runtime revision.

For Legacy chat, the model receives complete recent user and assistant pairs from the selected history and provider route, within the configured context allowance. [V2 Clothing Search](ai/modules.md#advanced-clothing-search) uses the current prompt and saved criteria. Full original text remains available from the history endpoint. [Chat contracts](../Common/AICore.Contracts/Models/ChatRequestDto.cs)

For turns migrated from schema v1, the replay check uses the stored history as the originally requested history. A request that moved to another history before completion can therefore return `SessionConflict` when replayed with its original history selection. Retrieve the recorded turn through `GET /api/sessions/{sessionId}/turns/{requestId}`. [Session REST endpoints](#session-rest-endpoints)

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
| `15` | `InvalidSessionRequest` | Session identifiers or explicit branch parameters are invalid. |
| `16` | `SessionNotFound` | The session or requested history is absent from the current scope. |
| `17` | `SessionConflict` | The request ID conflicts, the session is archived, or the history has an open turn. |
| `18` | `SessionTurnPending` | The same request is already in progress. |
| `19` | `SessionTurnInterrupted` | A prior attempt was cancelled or interrupted. Its outcome is available through the turn endpoint. |
| `20` | `ContextLimitExceeded` | The current prompt and output allowance exceed the context limit. |
| `21` | `SessionBudgetExceeded` | A reservation would exceed the session or branch limit, including any outstanding reservations. |
| `22` | `SessionModelUnavailable` | The active route lacks a matching context profile or cannot support its configured limits. |
| `23` | `SessionStorageUnavailable` | Session storage or required finalization is unavailable. |

When a console invocation is cancelled, the client stops its SignalR connection. The hub propagates `Context.ConnectionAborted` through the application and module to the provider request. A disconnect can prevent a reply from reaching the caller.

A stateful turn records its terminal status independently of the connection lifetime. A call whose dispatch may have occurred retains its reservation as an uncertain estimate when no verified usage arrives. Retry the original request ID to retrieve its outcome. The API does not automatically repeat a potentially billed provider operation.
