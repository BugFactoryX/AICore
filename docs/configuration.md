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
| `Api.BaseUrl` | Defaults to `http://127.0.0.1:5000`. A supplied URL must use HTTP loopback with a positive port and contain no credentials, query, fragment, or path beyond `/`. Set `Api__BaseUrl` in the relevant processes to run another local API. |
| `Localization.DefaultCulture` | A valid .NET culture. Resources are available for `en`, `hu`, and `ru`. The supplied value is `hu`, and the options default is `en` when the setting is omitted. |

The API uses the address to configure its listener and allowed host. The console, Benchmark CLI, and MCP host use the value as the API target. The API and console load [RESX resources](../Common/AICore.Localization/Resources/) for their localized messages.

## Local data directory

The API, Console, Benchmark CLI, and MCP default to `AICore.Data` inside the current user's local application data directory. This is `%LOCALAPPDATA%/AICore.Data` on Windows and typically `~/.local/share/AICore.Data` on Linux. API startup and ChatGPT sign-in initialize a missing default directory with owner-only access.

For an existing installation, set `LocalData.RootPath` or its process override `LocalData__RootPath` in each host that uses the alternate data. The explicit directory must already exist, be absolute and local, and live outside Git and symlinks or reparse points. Windows requires the current user as owner and sole allowed principal, with access inherited by new items. On Unix, directories are owner-only and secret files are owner read and write.

The Benchmark CLI and MCP check the directory when they first access run storage or Benchmark credentials. Packaged benchmark profiles and fixtures can be read before the directory is provisioned.

| Relative path | Contents |
| --- | --- |
| `Secrets/secrets.json` | Per-connection LLM API keys under `LLMConnections`, the legacy `Elasticsearch.ApiKey`, and scoped v2 keys under `Elasticsearch.CatalogSeedKeys` |
| `Secrets/session-client.key` | Local bearer credential for Interactive scope |
| `Secrets/benchmark-session-client.key` | Distinct local bearer credential for Benchmark scope |
| `ChatGPT/` | OAuth session and lock. Windows sessions retain current-user DPAPI protection. |
| `Sessions/aicore-sessions.sqlite3` | Interactive conversations and their usage ledger |
| `Sessions/Backups/` | Interactive SQLite snapshots |
| `Benchmark/Sessions/aicore-benchmark-sessions.sqlite3` | Separate benchmark session database |
| `Benchmark/<run-id>/` | Benchmark journals, results and reports |

For an existing installation, stop the old API and benchmark processes before moving data. Transfer the existing `IACore/ChatGPT` session file as bytes under the same Windows account. Copy the complete benchmark run directories from `IACore/Benchmark` under local application data or the previous `IACORE_BENCHMARK_DATA_ROOT`. Confirm the destination contents and access permissions before removing a legacy copy.

## Session storage and access

The API passes the packaged `Sessions` section to `AddSessions`. Enable sessions explicitly in the API's settings. Run a separate API instance on another loopback port for the Benchmark scope.

| Setting | Accepted values and defaults |
| --- | --- |
| `Sessions.Enabled` | Boolean, default `false`. First start creates the key when the scope has no previous data. A scope with an existing database requires its original key. |
| `Sessions.Scope` | `Interactive` (default) or `Benchmark`. Each scope uses a separate database and key under `LocalData.RootPath`. |
| `Sessions.StorageTimeoutSeconds` | SQLite lock timeout from 1 to 30 seconds, default 5. |
| `Sessions.ContextLimitTokens` | Local maximum input plus output allowance. The default is 16,384. The effective allowance also respects the model's context window. |
| `Sessions.Models` | Context and output limits keyed by the already selected connection, provider, and model, with an optional tariff per entry. |
| `Sessions.Budget.MaxTokens` | Optional positive total token limit shared by every branch in the session. |
| `Sessions.Budget.CostLimitMicros` | Optional positive session cost limit in millionths of one currency unit. Requires `Currency`. |
| `Sessions.Budget.BranchMaxTokens` | Optional positive total token limit within one history. |
| `Sessions.Budget.BranchCostLimitMicros` | Optional positive cost limit within one history, using `Currency`. |
| `Sessions.Budget.Currency` | Three uppercase letters for the money limit currency. Required when a money limit is set. |

First start publishes a distinct random 32-byte key atomically for each enabled, empty scope. Existing keys retain the same 64-hexadecimal-character format and owner-only access. REST and SignalR use that key in the `Authorization` header. Keep the keys and data outside the repository. Changes to the keys, scope, and budget take effect when the API restarts.

For Console chat, enable `Sessions.Enabled` on the API and select the `Interactive` scope. Point both processes to the same loopback address and data root under the same OS user. The Console loads `Secrets/session-client.key` for its session requests. Restart both processes after rotating that key. [Console controls](getting-started.md#use-the-console-chat)

The bundled model limits cover the shipped GPT-6.1 Terra and Qwen3 8B connections. A profile identifies the effective connection from `active-modules.json`. Without a matching profile the API rejects a stateful model call. The context calculation reserves output capacity and estimates input from UTF-8 bytes plus fixed message framing. Costs require a matching currency and a sourced, versioned tariff. [GPT-6.1 Terra model limits](https://developers.openai.com/api/docs/models/gpt-6.1-terra) · [Qwen3 model limits](https://ollama.com/library/qwen3)

The bundled Terra tariff uses the Standard short-context band and default 30-minute cache writes, verified on 2026-12-11. The application reserves input at the higher uncached or cache-write rate and replaces the estimate when a usable breakdown arrives. An incomplete breakdown retains a conservative estimate. The token budget counts at least the known input and output quantities, including cached input, cache writes and reasoning output when their parent totals are missing. If neither a complete input/output breakdown nor a reported or estimated total exists, the token budget remains unknown. The amount is the local budget calculation. Ollama has no bundled money rate. ChatGPT OAuth can use a context profile without token or money caps. A request using that authentication mode with a hard cap is rejected because the endpoint does not expose an output cap through this client. [OpenAI pricing](https://developers.openai.com/api/docs/pricing) · [OpenAI cache accounting](https://developers.openai.com/api/docs/guides/prompt-caching)

One API process at a time owns each scope's database. SQLite stores messages and usage in the protected directory with WAL journaling. The module's `ISessionStore.CreateBackup` operation can explicitly snapshot the interactive database into `Sessions/Backups/`. The feature has no scheduled backup runner. To verify a restore, place the snapshot at `Sessions/aicore-sessions.sqlite3` under a fresh protected data root. Keep the snapshot and any retained copies under owner-only access.

On startup the API upgrades version-one session databases in a transaction. The upgrade retains user and assistant entries, request identities, and recorded usage. Pending turns are then recovered as interrupted and outstanding reservations move to uncertain usage.

## Elasticsearch clothing catalog

The shipped `Elasticsearch` section contains `Enabled: true` and `Endpoint: "http://localhost:9200"`. HTTP is limited to loopback and the synthetic Legacy catalog, with anonymous transport. `Elasticsearch__Endpoint` overrides the packaged URL. `Enabled: false` disables catalog operations. The default request timeout is five seconds.

| Catalog | Index and contents | Credential for HTTPS in `Secrets/secrets.json` |
| --- | --- | --- |
| `Legacy` (default) | `iacore-clothing-products-v1`, five demo products | `Elasticsearch.ApiKey` |
| `Development` | `iacore-clothing-products-v2`, 1,000 generated families | `Elasticsearch.CatalogSeedKeys.Development` |
| `Benchmark` | `iacore-clothing-benchmark-v2`, 100 fixed families | `Elasticsearch.CatalogSeedKeys.Benchmark` |

Normal startup selects Legacy. For protected interactive V2 search, prepare with `--prepare-catalog Development`, then start with `--catalog Development`. Preparing creates or validates the exact catalog and exits before serving. Benchmark profiles resolve the matching read-only API target with the [`catalog` command](benchmarking.md#profile-and-dataset). Previously deployed `CatalogSeedProfile` and `CatalogSearchProfile` fields and their process overrides continue to load during migration. Use the single catalog command on newly configured hosts.

HTTPS requires `ClusterName`, `ClusterUuid`, `CertificateSha256`, and an API key from the private secrets file. The client checks the leaf fingerprint, certificate name and validity, and cluster identity, with proxies and redirects disabled. V2 uses the approved protected instance at `https://127.0.0.1:9201` with cluster name `aicore-cluster` and its scoped key. A Legacy key has cluster `monitor` and only the catalog's `create_index`, `create_doc`, `read`, `view_index_metadata`, and `monitor` permissions. A v2 preparation key also has `read` and `monitor` on the Legacy index and the listed write permissions only on its exact v2 index. [Dedicated setup](getting-started.md#prepare-the-dedicated-elasticsearch-instance) · [Elasticsearch privileges](https://www.elastic.co/docs/reference/elasticsearch/security-privileges)

Automatic HTTP seed requires the explicit AICore Compose node marker on a single node. A missing catalog is created with the owned mapping. A pre-existing unmarked index is read-only if its strict Legacy mapping is compatible. Before inserting products, startup checks the concrete index UUID, zero count, and unused primary sequence; it verifies the cluster and seed opt-in again before writing. Seed operations use deterministic IDs and create-only writes under a private shared lease. After the Legacy seed becomes visible, the adapter reads back all five demo documents and checks their exact contents. A concurrent conflict with different content fails startup while preserving the stored document. The seed avoids ingest pipelines and preserves unexpected or partial data for review.

V2 maps `productName` and `description` as analyzed text. IDs and categorical fields are keywords. `rating`, `price`, and `originalPrice` use scaled decimals. `reviewCount` and `stockQuantity` use integers, and `availability` and `isOnSale` use booleans. Each variant is a strict nested object so its SKU, color, size, price, and stock remain associated. The mapping `_meta` records the profile, generator seed, generator version, and SHA-256 catalog revision. Startup verifies the stored families and variants against that revision while checking the concrete index sequence for changes. [Mapping implementation](../Infrastructure/AICore.Elasticsearch/SeedGenerators/ClothingIndexMapping.cs) · [Elasticsearch nested fields](https://www.elastic.co/docs/reference/elasticsearch/mapping-reference/nested)

The legacy demo returns up to 20 hits per request. Its filtered searches validate extracted values against complete facets. The v2 search returns up to ten product families per page, with only the variants that match the same set of variant conditions. [Advanced clothing search](ai/modules.md#advanced-clothing-search)

## Active module and model connection

In `active-modules.json`, `ActiveModules.Chat` contains one or more objects with `Id` and `ConnectionId`. Each `Id` must identify a module registered in the API and be unique in the list. Each `ConnectionId` must identify an entry in `LLMConnections`. The API compares IDs without regard to case.

Each `LLMConnections` entry describes one model connection. Application owns the module selection options, Infrastructure owns the connection options, and the API loader validates the JSON shapes and cross-references before using the Infrastructure factory to bind a client. Restart the API to apply binding changes. For an older published copy, remove the former `Enabled` property from its LLM connections. [Module options](../Application/AICore.Modules/Configurations/ActiveModulesOptions.cs) · [Connection options](../Infrastructure/AICore.LLMClients/Configurations/LlmConnectionOptions.cs) · [API loader](../Presentation/AICore.API/Startup/ChatConfiguration.cs)

| Field | Validation or use |
| --- | --- |
| `Id` | Required non-empty connection ID, unique without regard to case. |
| `Provider` | Required. Use `Ollama` or `OpenAI`. |
| `Endpoint` | Optional absolute HTTP or HTTPS URL with no credentials, query, or fragment. Defaults to `http://localhost:11434` for Ollama or `https://api.openai.com/v1/` for OpenAI. |
| `ModelId` | Required, non-empty ID of the model used by this connection. |
| `ApiKey` | Keep this field empty in `llm-connections.json`. Supply `LLMConnections:<Id>:ApiKey` in the protected local `Secrets/secrets.json` or through the per-connection environment override. Non-loopback endpoints require HTTPS when using a key. |
| `UseChatGPT` | Enables the ChatGPT plan OAuth mode. It requires the official Responses endpoint and is mutually exclusive with API keys. |
| `Temperature` | Required for Ollama connections. OpenAI API-key or unauthenticated connections may omit it. Any value must be finite and non-negative. Omit for ChatGPT plan usage. |
| `MaxTokens` | Required for Ollama connections. OpenAI API-key or unauthenticated connections may omit it. Any value must be a positive integer. Omit for ChatGPT plan usage. |
| `TimeoutSeconds` | Optional positive integer within the HTTP client's limit. Defaults to 300. |

The supplied `ClothingSearch` configuration selects `OpenAIChatGPT` with model `gpt-6.1-terra`. Use `OpenAI` for the API-key connection or `OllamaConnectionQwen3` for `qwen3:8b` with temperature `0.2` and a 2048-token generation limit. The Ollama adapter fixes thinking off. A stateful call uses the session model profile for the selected route. [Provider capabilities](ai/llm-providers.md#provider-capabilities-in-aicore) · [Session model profiles](#session-storage-and-access)

When reusing an older output copy, update any `LLMConnections` entry that still uses `AuthenticationType` to the current `ApiKey` and `UseChatGPT` shape. The local catalog uses its own [Elasticsearch authentication settings](#elasticsearch-clothing-catalog).

For API-key mode, set `UseChatGPT` to `false`. In the protected `Secrets/secrets.json`, set the `ApiKey` property on the connection object under `LLMConnections`. For the supplied OpenAI connection the path is `LLMConnections:OpenAI:ApiKey`. The environment variable `LLMConnections__OpenAI__ApiKey` can override it. The same lookup applies to Ollama. Keep the key outside the repository and shell command history. Restart the API after changing a key. An empty effective key with `UseChatGPT` set to `false` sends requests without an authorization header.

To switch models, update `ModelId` to a model available at the selected provider endpoint. To keep both configurations, add a connection with a unique ID to the existing `LLMConnections` array and set that ID on the module's `ConnectionId`. For stateful calls, update the matching entry in `Sessions.Models` or add one for the new connection. Match `ConnectionId` and `Provider` case-insensitively and use the exact, case-sensitive `ModelId`. Set `ContextWindowTokens` and `MaxOutputTokens` for the selected model. After restarting the API, use [active-module metadata](api-reference.md#rest-endpoints) to confirm the provider and model.

### OpenAI with ChatGPT OAuth

Each chat module uses its configured `ConnectionId`. `--chatgpt-models` uses the first active connection with `UseChatGPT` set to `true`. OAuth connections share the local ChatGPT account session. An OpenAI OAuth connection uses `https://api.openai.com/v1/` with `UseChatGPT` set to `true`. Leave `ApiKey` empty, omit `Temperature` and `MaxTokens`, and leave both credential sources unset for that connection ID. `TimeoutSeconds` applies to response generation, including reading the stream. Model discovery has a separate 30-second timeout.

Rebuild after selecting a model so the API reads the updated output copy. [Provider selection](../README.md#llm-providers) · [OAuth session guide](ai/llm-providers.md#chatgpt-oauth) · [Configuration rules](engineering-guidelines.md#configuration-hard-rules)

## API diagnostics

Console logging includes a `ChatId` scope on every chat event. The API returns the same ID in `correlationId`, and the Console displays it for chat errors. Use the ID to trace the selected connection, intent, provider and Elasticsearch timings, result counts, and sanitized failures.

Sentry export requires an approved destination. Set `Sentry__Enabled=true` and supply the HTTPS DSN from approved local or deployment configuration in `Sentry__Dsn`. With either missing, diagnostics stay in Console logging. The export accepts the API's explicit chat failure event and rebuilds it from the sanitized message. Prompts, provider responses, credentials, request data, and breadcrumbs are excluded.

## Legacy compatibility identifiers

AICore retains the catalog index naming used before the rename.

| Identifier | Compatibility |
| --- | --- |
| `iacore-clothing-products-v1` and the `iacore-` index prefix | The API continues to read the existing Elasticsearch index with its current mappings and document IDs. |

Changing the catalog identifier requires a separately approved data or configuration migration. See [local data migration](#local-data-directory) for sessions and benchmark outputs.
