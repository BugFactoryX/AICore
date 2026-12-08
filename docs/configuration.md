# Configuration

## File locations

[`Common/AICore.Configurations/Configurations/`](../Common/AICore.Configurations/Configurations/) holds the runtime JSON. The [Configurations project](../Common/AICore.Configurations/AICore.Configurations.csproj) copies `appsettings.json` to `Configurations/` in build and publish outputs for API, Console, and Benchmark. MCP receives the same file through its Benchmark reference. The [API project](../Presentation/AICore.API/AICore.API.csproj) also links and copies `active-modules.json` and `llm-connections.json` into its output `Configurations/` directory.

| File | Loaded by | Typed settings |
| --- | --- | --- |
| `appsettings.json` | API, Console, Benchmark CLI, MCP | `ApiOptions`, `LocalizationOptions` for the API and Console, and `ElasticsearchOptions` with `ElasticsearchIndicesOptions` for the API |
| `active-modules.json` | API | `ActiveModulesOptions` and its `Chat` list of `ActiveModuleOptions` |
| `llm-connections.json` | API | A list of `LlmConnectionOptions` under `LLMConnections` |
| `Benchmarks/Profiles/*.json` | Benchmark CLI, MCP | `BenchmarkOptions` under `BenchmarkProfile` |

[`AppSettings.Load()`](../Common/AICore.Configurations/AppSettings.cs) reads shared settings relative to `AppContext.BaseDirectory`. [`ChatConfiguration`](../Presentation/AICore.API/Startup/ChatConfiguration.cs) loads the backend files from the same directory for the web API and `--chatgpt-models`. The loaders check the JSON structure and reject duplicate properties. Direct bindings use the owning type's `SectionName`. Nested `Chat` and `Indices` models bind through their parent. The Benchmark loader reads packaged profiles separately from host settings.

The import command requires the `Elasticsearch` section. Sign-in and sign-out can run without the chat or search configuration. Shared localization settings supply the display culture when available.

The [sample catalog](../Common/AICore.Configurations/Data/clothing-products.json) stays in `Data/` in the checkout. Pass its path explicitly to the import command when preparing a local Elasticsearch catalog.

For a source checkout, edit the owning JSON and rebuild to copy it to the output. For a published host, update its packaged JSON and restart the relevant process. Update the shared API address in every host copy that needs to communicate with it.

## Shared address and culture

| Setting | Accepted values and defaults |
| --- | --- |
| `Api.BaseUrl` | Required absolute HTTP loopback URL with a positive port and no credentials, query, fragment, or path beyond `/`. Ships as `http://127.0.0.1:5000`. |
| `Localization.DefaultCulture` | A valid .NET culture. Resources are available for `en`, `hu`, and `ru`. The supplied value is `hu`, and the options default is `en` when the setting is omitted. |

The API uses the address to configure its listener and allowed host. The console, Benchmark CLI, and MCP host use the value as the API target. The API and console load [RESX resources](../Common/AICore.Localization/Resources/) for their localized messages.

## Elasticsearch clothing catalog

The API binds and validates the `Elasticsearch` section. The supplied configuration enables the catalog at `http://localhost:9200` with `AuthenticationType` set to `None`, a five-second request timeout, and `Indices.ClothingProducts` set to `iacore-clothing-products-v1`. The endpoint must be loopback HTTP(S) without credentials, a path beyond `/`, a query, or a fragment. The index must be a concrete lowercase `iacore-` name. With `Enabled` set to `false`, the import command fails and clothing search returns `requestFailed`.

The explicit [catalog import command](getting-started.md#import-the-clothing-catalog) creates the index if needed and checks its mapping. The mapping uses one shard, zero replicas, and six keyword fields named `productId`, `productType`, `brand`, `audience`, `color`, and `size`. The `productType.text` subfield holds the analyzed product type. The import uses bulk create with `productId` as the Elasticsearch document ID. Normal API startup leaves the catalog untouched. Elasticsearch supplies all runtime catalog values and hits.

The demo returns up to 20 hits per request. A filtered search reports an error if a field has more than 128 distinct catalog values. The application uses those facets to validate the extracted values after the model call.

## Active module and model connection

In `active-modules.json`, `ActiveModules.Chat` contains one or more objects with `Id` and `ConnectionId`. Each `Id` must identify a module registered in the API and be unique in the list. Each `ConnectionId` must identify an entry in `LLMConnections`. The API compares IDs without regard to case.

Each `LLMConnections` entry describes one model connection. Activate modules and assign connections through `ActiveModules.Chat`. For an older published copy, remove the former `Enabled` property from its LLM connections. Before serving requests, the API validates the connection Options and uses the Infrastructure factory to construct a client for each active module. Construction and metadata access require no provider calls or OAuth session reads. Restart the API to apply binding changes. [Factory resolution](ai/llm-providers.md#connection-resolution)

| Field | Validation or use |
| --- | --- |
| `Id` | Required non-empty connection ID, unique without regard to case. |
| `Provider` | Required. Use `Ollama` or `OpenAI`. |
| `Endpoint` | Required absolute HTTP or HTTPS URL with no credentials, query, or fragment. |
| `ModelId` | Required, non-empty ID of the model used by this connection. |
| `ApiKey` | Keep the JSON field empty. If authorized for the target, supply the key through approved configuration for `LLMConnections:<Id>:ApiKey`. Non-loopback endpoints require HTTPS when using a key. |
| `UseChatGPT` | Enables the ChatGPT plan OAuth mode. It requires the official Responses endpoint and is mutually exclusive with API keys. |
| `Temperature` | Required for Ollama connections. OpenAI API-key or unauthenticated connections may omit it. Any value must be finite and non-negative. Omit for ChatGPT plan usage. |
| `MaxTokens` | Required for Ollama connections. OpenAI API-key or unauthenticated connections may omit it. Any value must be a positive integer. Omit for ChatGPT plan usage. |
| `TimeoutSeconds` | Required positive integer within the HTTP client's limit. |

The supplied `ClothingSearch` configuration selects connection `OpenAI` with model `gpt-6.1-terra` and `UseChatGPT` enabled. The alternative `OllamaConnectionQwen3` uses `qwen3:8b` at `http://localhost:11434` with temperature `0.2`, a `2048`-token generation limit, and a `300`-second timeout.

When reusing an older output copy, update any `LLMConnections` entry that still uses `AuthenticationType` to the current `ApiKey` and `UseChatGPT` shape. `Elasticsearch.AuthenticationType` is a separate setting and remains `None` for the supported local catalog.

For API-key mode, set `UseChatGPT` to `false` and inject `LLMConnections__<Id>__ApiKey` into the API process from your local secret store. For example, the supplied OpenAI connection reads `LLMConnections__OpenAI__ApiKey`. The ID identifies the connection independently of its position in the array. Keep the actual key outside the JSON and shell command history. Restart the API after changing a key. An empty key with `UseChatGPT` set to `false` sends requests without an authorization header.

To switch models, update `ModelId` to a model available at the selected provider endpoint. To keep both configurations, add a connection with a unique ID to the existing `LLMConnections` array and set that ID on the module's `ConnectionId`. After restarting the API, use [active-module metadata](api-reference.md#rest-endpoints) to confirm the provider and model.

### OpenAI with ChatGPT OAuth

Each chat module uses its configured `ConnectionId`. `--chatgpt-models` uses the first active connection with `UseChatGPT` set to `true`. OAuth connections share the local ChatGPT account session. An OpenAI OAuth connection uses `https://api.openai.com/v1/` with `UseChatGPT` set to `true`. Leave `ApiKey` empty, omit `Temperature` and `MaxTokens`, and leave the connection's API-key override unset. `TimeoutSeconds` applies to response generation, including reading the stream. Model discovery has a separate 30-second timeout.

Rebuild after selecting a model so the API reads the updated output copy. See the [copyable OpenAI configuration](../README.md#chatgpt-oauth-quick-start), the [OAuth session guide](ai/llm-providers.md#chatgpt-oauth), and the [Engineering Guidelines](engineering-guidelines.md#configuration-hard-rules).

## API diagnostics

Console logging includes a `ChatId` scope on every chat event. The API returns the same ID in `correlationId`, and the Console displays it for chat errors. Use the ID to trace the selected connection, intent, provider and Elasticsearch timings, result counts, and sanitized failures.

Sentry export requires an approved destination. Set `Sentry__Enabled=true` and supply the HTTPS DSN from approved local or deployment configuration in `Sentry__Dsn`. With either missing, diagnostics stay in Console logging. The export accepts the API's explicit chat failure event and rebuilds it from the sanitized message. Prompts, provider responses, credentials, request data, and breadcrumbs are excluded.

## Legacy compatibility identifiers

AICore uses the following identifiers to reach data and integrations created before the rename.

| Identifier | Compatibility |
| --- | --- |
| `iacore-clothing-products-v1` and the `iacore-` index prefix | The API continues to read the existing Elasticsearch index with its current mappings and document IDs. |
| `IACore/ChatGPT` under local application data | The authentication client opens the existing per-user OAuth session and its protected credentials. |
| `IACore/Benchmark` and `IACORE_BENCHMARK_DATA_ROOT` | Benchmark and MCP continue to read existing checkpoints, reports, and explicitly configured result roots. |

Changing these storage identifiers requires a separately approved data or configuration migration.
