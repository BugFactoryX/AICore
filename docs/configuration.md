# Configuration

## File locations

[`Tools/IACore.Configurations/Configurations/`](../Tools/IACore.Configurations/Configurations/) holds the runtime JSON. Build and publish copy the files beside each executable under `Configurations/`.

| File | Loaded by | Typed settings |
| --- | --- | --- |
| `appsettings.json` | API, Console, Benchmark CLI, MCP | `ApiSettings`, `LocalizationSettings` for the API and Console, and `ElasticsearchSettings` for the API |
| `active-modules.json` | API | `ActiveModulesConfiguration` and `ActiveModuleConfiguration` |
| `llm-connections.json` | API | A list of `LlmConnectionConfiguration` entries |

[`AppSettings.Load()`](../Tools/IACore.Configurations/AppSettings.cs) reads shared settings relative to `AppContext.BaseDirectory`. The [API composition root](../Presentation/IACore.API/DependencyInjection/ServiceRegistration.cs) loads the backend files from the same directory. The loaders check the JSON structure and reject duplicate properties. The hosts bind the resulting sections to typed options. The module and LLM-connection files each have one top-level section named for the settings they supply.

For a source checkout, edit the owning JSON and rebuild to copy it to the output. For a published host, update its packaged JSON and restart the relevant process. Update the shared API address in every host copy that needs to communicate with it.

## Shared address and culture

| Setting | Accepted values and defaults |
| --- | --- |
| `Api.BaseUrl` | Required absolute HTTP loopback URL with a positive port and no credentials, query, fragment, or path beyond `/`. Ships as `http://127.0.0.1:5000`. |
| `Localization.DefaultCulture` | A valid .NET culture. Resources are available for `en`, `hu`, and `ru`. The supplied value is `hu`, and the options default is `en` when the setting is omitted. |

The API uses the address to configure its listener and allowed host. The console, Benchmark CLI, and MCP host use the value as the API target. The API and console load [RESX resources](../Common/IACore.Localization/Resources/) for their localized messages.

## Elasticsearch clothing catalog

The API binds and validates the `Elasticsearch` section. The supplied configuration enables the catalog at `http://localhost:9200` with `AuthenticationType` set to `None`, a five-second request timeout, and `Indices.ClothingProducts` set to `iacore-clothing-products-v1`. The endpoint must be loopback HTTP(S) without credentials, a path beyond `/`, a query, or a fragment. The index must be a concrete lowercase `iacore-` name. With `Enabled` set to `false`, the import command fails and clothing search returns `requestFailed`.

The explicit [catalog import command](getting-started.md#import-the-clothing-catalog) creates the index if needed and checks its mapping. The mapping uses one shard, zero replicas, and six keyword fields named `productId`, `productType`, `brand`, `audience`, `color`, and `size`. The `productType.text` subfield holds the analyzed product type. The import uses bulk create with `productId` as the Elasticsearch document ID. Normal API startup leaves the catalog untouched. Elasticsearch supplies all runtime catalog values and hits.

The demo returns up to 20 hits per request. A search reports an error if a field has more than 128 distinct catalog values, so the model receives a complete vocabulary for each accepted request.

## Active module and model connection

In `active-modules.json`, `ActiveModules.Chat` contains exactly one object with `Id` and `ConnectionId`. `Id` must identify a module registered in the API. `ConnectionId` must identify an enabled entry in `LLMConnections`. The API compares IDs without regard to case.

Each `LLMConnections` entry describes one model endpoint.

| Field | Validation or use |
| --- | --- |
| `Id` | Required non-empty connection ID, unique without regard to case. |
| `Enabled` | Boolean. The active module must select an enabled connection. |
| `Provider` | Required. Enabled entries must use `Ollama`. |
| `Endpoint` | Required absolute HTTP or HTTPS URL with no credentials, query, or fragment. |
| `ModelId` | String required in the JSON. Must be non-empty for enabled entries. |
| `AuthenticationType` | Required. Enabled Ollama connections use `None`. |
| `Temperature` | Required for enabled connections. Must be finite and non-negative. |
| `MaxTokens` | Required positive integer for enabled connections. |
| `TimeoutSeconds` | Required positive integer for enabled connections, within the HTTP client's limit. Also validated when present on disabled entries. |

The default `ClothingSearch` module selects `OllamaConnectionQwen3`. That connection uses `qwen3:8b` at `http://localhost:11434` with temperature `0.2`, a `2048`-token generation limit, and a `300`-second timeout.

To switch models, make the model available on the configured Ollama server, then update `ModelId` on the selected connection. To keep both configurations, add a distinct Ollama connection with a unique ID to the existing `LLMConnections` array and select it through `ActiveModules.Chat[0].ConnectionId`. After restarting the API, use [active-module metadata](api-reference.md#rest-endpoints) to confirm the provider and model.

See the [Engineering Guidelines](engineering-guidelines.md#configuration-hard-rules) for repository configuration rules.
