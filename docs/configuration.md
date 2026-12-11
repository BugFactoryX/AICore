# Configuration

## File locations

[`Common/AICore.Configurations/Configurations/`](../Common/AICore.Configurations/Configurations/) holds the runtime JSON. The [Configurations project](../Common/AICore.Configurations/AICore.Configurations.csproj) copies `appsettings.json` to `Configurations/` in build and publish outputs for API, Console, and Benchmark. MCP receives the same file through its Benchmark reference. The [API project](../Presentation/AICore.API/AICore.API.csproj) also links and copies `active-modules.json` and `llm-connections.json` into its output `Configurations/` directory.

| File | Loaded by | Typed settings |
| --- | --- | --- |
| `appsettings.json` | API, Console, Benchmark CLI, MCP | `ApiOptions`, `LocalizationOptions` for the API and Console, `LocalDataOptions`, and `ElasticsearchOptions` and `SessionsOptions` with their nested options for the API |
| `active-modules.json` | API | `ActiveModulesOptions` and its `Chat` list of `ActiveModuleOptions` |
| `llm-connections.json` | API | A list of `LlmConnectionOptions` under `LLMConnections` |
| `Benchmarks/Profiles/*.json` | Benchmark CLI, MCP | `BenchmarkOptions` under `BenchmarkProfile` |

[`AppSettings.Load()`](../Common/AICore.Configurations/AppSettings.cs) reads shared settings relative to `AppContext.BaseDirectory`. [`ChatConfiguration`](../Presentation/AICore.API/Startup/ChatConfiguration.cs) loads the backend files from the same directory for the web API and `--chatgpt-models`. The loaders check the JSON structure and reject duplicate properties. Direct bindings use the owning type's `SectionName`. Nested `Chat` and `Indices` models bind through their parent. The Benchmark loader reads packaged profiles separately from host settings.

Sign-in and sign-out use the shared local data directory and display culture. They can run without the chat or search configuration.

For a source checkout, edit the owning JSON and rebuild to copy it to the output. For a published host, update its packaged JSON and restart the relevant process. Update the shared API address in every host copy that needs to communicate with it.

## Shared address and culture

| Setting | Accepted values and defaults |
| --- | --- |
| `Api.BaseUrl` | Required absolute HTTP loopback URL with a positive port and no credentials, query, fragment, or path beyond `/`. Ships as `http://127.0.0.1:5000`. |
| `Localization.DefaultCulture` | A valid .NET culture. Resources are available for `en`, `hu`, and `ru`. The supplied value is `hu`, and the options default is `en` when the setting is omitted. |

The API uses the address to configure its listener and allowed host. The console, Benchmark CLI, and MCP host use the value as the API target. The API and console load [RESX resources](../Common/AICore.Localization/Resources/) for their localized messages.

## Local data directory

The API, Console, Benchmark CLI, and MCP use `LocalData.RootPath` from the common `appsettings.json`. Set `LocalData__RootPath` in their process environments to override the root. Provision an existing absolute local directory outside Git and reparse points. On Windows, the current user must own the directory and be its sole allowed principal, with private access inherited by new files and directories. On Unix, restrict directories to the owner and secret files to owner read and write.

| Relative path | Contents |
| --- | --- |
| `Secrets/secrets.json` | Per-connection LLM API keys under `LLMConnections` and `Elasticsearch.ApiKey` for the enabled catalog |
| `Secrets/session-client.key` | Local bearer credential for Interactive scope |
| `Secrets/benchmark-session-client.key` | Distinct local bearer credential for Benchmark scope |
| `ChatGPT/` | OAuth session and lock. Windows sessions retain current-user DPAPI protection. |
| `Sessions/aicore-sessions.sqlite3` | Interactive conversations and their usage ledger |
| `Sessions/Backups/` | Interactive SQLite snapshots |
| `Benchmark/Sessions/aicore-benchmark-sessions.sqlite3` | Separate benchmark session database |
| `Benchmark/<run-id>/` | Benchmark journals, results and reports |

For an existing installation, stop the old API and benchmark processes before moving data. Transfer the existing `IACore/ChatGPT` session file as bytes under the same Windows account. Copy the complete benchmark run directories from `IACore/Benchmark` under local application data or the previous `IACORE_BENCHMARK_DATA_ROOT`. Confirm the destination contents and access permissions before removing a legacy copy.

## Session storage and access

The API composition root passes the settings from the existing packaged `appsettings.json` to `AddSessions`. The module binds and validates the `Sessions` section at startup. Set the scope and provision its key before enabling the feature. Run a separate API instance on another loopback port to exercise the Benchmark scope.

| Setting | Accepted values and defaults |
| --- | --- |
| `Sessions.Enabled` | Boolean, default `false`. Enabling it requires a readable private key for the selected scope. |
| `Sessions.Scope` | `Interactive` (default) or `Benchmark`. Each scope uses a separate database and key under `LocalData.RootPath`. |
| `Sessions.StorageTimeoutSeconds` | SQLite lock timeout from 1 to 30 seconds, default 5. |
| `Sessions.ContextLimitTokens` | Local maximum input plus output allowance. The default is 16,384. The effective allowance also respects the model's context window. |
| `Sessions.Models` | Context and output limits keyed by the already selected connection, provider, and model, with an optional tariff per entry. |
| `Sessions.Budget.MaxTokens` | Optional positive total token limit shared by every branch in the session. |
| `Sessions.Budget.CostLimitMicros` | Optional positive session cost limit in millionths of one currency unit. Requires `Currency`. |
| `Sessions.Budget.BranchMaxTokens` | Optional positive total token limit within one history. |
| `Sessions.Budget.BranchCostLimitMicros` | Optional positive cost limit within one history, using `Currency`. |
| `Sessions.Budget.Currency` | Three uppercase letters for the money limit currency. Required when a money limit is set. |

Generate a distinct random 32-byte key for each enabled scope. Store its 64 hexadecimal characters, optionally followed by LF or CRLF, in the corresponding `.key` file listed above. Apply the same owner-only access as for other private local data. Use the `Authorization` header for REST and the SignalR connection. Keep key files and all session data outside the repository. Changes to the keys, scope, and budget take effect when the API restarts.

For Console chat, enable `Sessions.Enabled` on the API and select the `Interactive` scope. Point both processes to the same loopback address and data root under the same OS user. The Console loads `Secrets/session-client.key` for its session requests. Restart both processes after rotating that key. [Console controls](getting-started.md#use-the-console-chat)

The bundled model limits cover the shipped GPT-6.1 Terra and Qwen3 8B connections. A profile identifies the effective connection from `active-modules.json`. Without a matching profile the API rejects a stateful model call. The context calculation reserves output capacity and estimates input from UTF-8 bytes plus fixed message framing. Costs require a matching currency and a sourced, versioned tariff. [GPT-6.1 Terra model limits](https://developers.openai.com/api/docs/models/gpt-6.1-terra) · [Qwen3 model limits](https://ollama.com/library/qwen3)

The bundled Terra tariff uses the Standard short-context band and default 30-minute cache writes, verified on 2026-12-11. The application reserves input at the higher uncached or cache-write rate and replaces the estimate when a usable breakdown arrives. An incomplete breakdown retains a conservative estimate. The amount is the local budget calculation. Ollama has no bundled money rate. ChatGPT OAuth can use a context profile without token or money caps. A request using that authentication mode with a hard cap is rejected because the endpoint does not expose an output cap through this client. [OpenAI pricing](https://developers.openai.com/api/docs/pricing) · [OpenAI cache accounting](https://developers.openai.com/api/docs/guides/prompt-caching)

One API process at a time owns each scope's database. SQLite stores messages and usage in the protected directory with WAL journaling. The module's `ISessionStore.CreateBackup` operation can explicitly snapshot the interactive database into `Sessions/Backups/`. The feature has no scheduled backup runner. To verify a restore, place the snapshot at `Sessions/aicore-sessions.sqlite3` under a fresh protected data root. Keep the snapshot and any retained copies under owner-only access.

On startup the API upgrades version-one session databases in a transaction. The upgrade retains user and assistant entries, request identities, and recorded usage. Pending turns are then recovered as interrupted and outstanding reservations move to uncertain usage.

## Elasticsearch clothing catalog

The API binds and validates the `Elasticsearch` section. The supplied configuration selects `https://127.0.0.1:9201`, `AuthenticationType: ApiKey`, a five-second request timeout, and `Indices.ClothingProducts: iacore-clothing-products-v1`. Use a loopback HTTPS address with a root path and no URI credentials, query, or fragment. Port 9200 is reserved for other Elasticsearch services. Set `Elasticsearch.ApiKey` in the protected external `Secrets/secrets.json` file. With `Enabled` set to `false`, startup skips the seed and catalog searches return `RequestFailed`.

`CertificateSha256` pins the TLS leaf for the shared read/write transport. The client also verifies the certificate name and validity and disables redirects and proxies. `ClusterName` and `ClusterUuid` identify the [dedicated AICore instance](getting-started.md#prepare-the-dedicated-elasticsearch-instance). Search and facets check cluster and concrete index identity, and reject a catalog revision change during the read.

Before listening, startup takes the `elasticsearch-seed.lock` file lease under `LocalData.RootPath`. AICore processes sharing that root serialize seed attempts. The seed verifies the strict mapping and a complete explicit zero count before creating five deterministic IDs. It disables the default ingest pipeline and rejects a final pipeline. It waits for the created documents to become searchable. A partial seed causes a startup diagnostic while preserving existing documents. Keep administrative index changes outside the seed window. The lease coordinates AICore writers using the same root.

The demo returns up to 20 hits per request. A filtered search reports an error if a field has more than 128 distinct catalog values. The application uses those facets to validate the extracted values after the model call.

## Active module and model connection

In `active-modules.json`, `ActiveModules.Chat` contains one or more objects with `Id` and `ConnectionId`. Each `Id` must identify a module registered in the API and be unique in the list. Each `ConnectionId` must identify an entry in `LLMConnections`. The API compares IDs without regard to case.

Each `LLMConnections` entry describes one model connection. Application owns the module selection options, Infrastructure owns the connection options, and the API loader validates the JSON shapes and cross-references before using the Infrastructure factory to bind a client. Restart the API to apply binding changes. For an older published copy, remove the former `Enabled` property from its LLM connections. [Module options](../Application/AICore.Modules/Configurations/ActiveModulesOptions.cs) · [Connection options](../Infrastructure/AICore.LLMClients/Configurations/LlmConnectionOptions.cs) · [API loader](../Presentation/AICore.API/Startup/ChatConfiguration.cs)

| Field | Validation or use |
| --- | --- |
| `Id` | Required non-empty connection ID, unique without regard to case. |
| `Provider` | Required. Use `Ollama` or `OpenAI`. |
| `Endpoint` | Required absolute HTTP or HTTPS URL with no credentials, query, or fragment. |
| `ModelId` | Required, non-empty ID of the model used by this connection. |
| `ApiKey` | Keep this field empty in `llm-connections.json`. Supply `LLMConnections:<Id>:ApiKey` in the protected local `Secrets/secrets.json` or through the per-connection environment override. Non-loopback endpoints require HTTPS when using a key. |
| `UseChatGPT` | Enables the ChatGPT plan OAuth mode. It requires the official Responses endpoint and is mutually exclusive with API keys. |
| `Temperature` | Required for Ollama connections. OpenAI API-key or unauthenticated connections may omit it. Any value must be finite and non-negative. Omit for ChatGPT plan usage. |
| `MaxTokens` | Required for Ollama connections. OpenAI API-key or unauthenticated connections may omit it. Any value must be a positive integer. Omit for ChatGPT plan usage. |
| `TimeoutSeconds` | Required positive integer within the HTTP client's limit. |

The supplied `ClothingSearch` configuration selects connection `OpenAI` with model `gpt-6.1-terra` in API-key mode. The alternative `OllamaConnectionQwen3` uses `qwen3:8b` at `http://localhost:11434` with temperature `0.2`, a `2048`-token generation limit, and a `300`-second timeout. The Ollama adapter fixes thinking off. Module entries select a connection through `ConnectionId`. For a stateful call, the session model profile supplies the context and output bounds for that route. [Provider capabilities](ai/llm-providers.md#provider-capabilities-in-aicore) · [Session model profiles](#session-storage-and-access)

When reusing an older output copy, update any `LLMConnections` entry that still uses `AuthenticationType` to the current `ApiKey` and `UseChatGPT` shape. The local catalog uses its own [Elasticsearch authentication settings](#elasticsearch-clothing-catalog).

For API-key mode, set `UseChatGPT` to `false`. In the protected `Secrets/secrets.json`, set the `ApiKey` property on the connection object under `LLMConnections`. For the supplied OpenAI connection the path is `LLMConnections:OpenAI:ApiKey`. The environment variable `LLMConnections__OpenAI__ApiKey` can override it. The same lookup applies to Ollama. Keep the key outside the repository and shell command history. Restart the API after changing a key. An empty effective key with `UseChatGPT` set to `false` sends requests without an authorization header.

To switch models, update `ModelId` to a model available at the selected provider endpoint. To keep both configurations, add a connection with a unique ID to the existing `LLMConnections` array and set that ID on the module's `ConnectionId`. After restarting the API, use [active-module metadata](api-reference.md#rest-endpoints) to confirm the provider and model.

### OpenAI with ChatGPT OAuth

Each chat module uses its configured `ConnectionId`. `--chatgpt-models` uses the first active connection with `UseChatGPT` set to `true`. OAuth connections share the local ChatGPT account session. An OpenAI OAuth connection uses `https://api.openai.com/v1/` with `UseChatGPT` set to `true`. Leave `ApiKey` empty, omit `Temperature` and `MaxTokens`, and leave both credential sources unset for that connection ID. `TimeoutSeconds` applies to response generation, including reading the stream. Model discovery has a separate 30-second timeout.

Rebuild after selecting a model so the API reads the updated output copy. See the [copyable OpenAI configuration](../README.md#chatgpt-oauth-quick-start), the [OAuth session guide](ai/llm-providers.md#chatgpt-oauth), and the [Engineering Guidelines](engineering-guidelines.md#configuration-hard-rules).

## API diagnostics

Console logging includes a `ChatId` scope on every chat event. The API returns the same ID in `correlationId`, and the Console displays it for chat errors. Use the ID to trace the selected connection, intent, provider and Elasticsearch timings, result counts, and sanitized failures.

Sentry export requires an approved destination. Set `Sentry__Enabled=true` and supply the HTTPS DSN from approved local or deployment configuration in `Sentry__Dsn`. With either missing, diagnostics stay in Console logging. The export accepts the API's explicit chat failure event and rebuilds it from the sanitized message. Prompts, provider responses, credentials, request data, and breadcrumbs are excluded.

## Legacy compatibility identifiers

AICore retains the catalog index naming used before the rename.

| Identifier | Compatibility |
| --- | --- |
| `iacore-clothing-products-v1` and the `iacore-` index prefix | The API continues to read the existing Elasticsearch index with its current mappings and document IDs. |

Changing the catalog identifier requires a separately approved data or configuration migration. See [local data migration](#local-data-directory) for sessions and benchmark outputs.
