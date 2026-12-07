# Architecture

AICore uses an ASP.NET Core API as its composition root. The console and benchmark runner reach it through the shared network contracts. Chat execution stays in the application, and provider-specific requests stay in Infrastructure.

## Project dependencies

The last column lists direct solution project references. Each name is prefixed with `AICore.` in the solution. The six solution folders match the physical project directories.

| Project | Responsibility | References |
| --- | --- | --- |
| [`API`](../Presentation/AICore.API/) | REST controllers, SignalR hub, and dependency injection | BusinessLogic, Modules, Contracts, Localization, Elasticsearch, LLMClients, Configurations |
| [`BusinessLogic`](../Application/AICore.BusinessLogic/) | Owns deterministic clothing catalog rules, models, and the product-search contract | Contracts |
| [`Modules`](../Application/AICore.Modules/) | Owns prompt orchestration, AI features, intent extraction, the Clothing Search plugin, and the provider-independent LLM contract | BusinessLogic, Contracts, Domain |
| [`Domain`](../Domain/AICore.Domain/) | Owns `ChatPrompt` and rejects blank prompt text | None |
| [`LLMClients`](../Infrastructure/AICore.LLMClients/) | Owns connection resolution, provider clients, and ChatGPT OAuth | Modules |
| [`Elasticsearch`](../Infrastructure/AICore.Elasticsearch/) | Implements the BusinessLogic catalog contract and explicit catalog import | BusinessLogic |
| [`Configurations`](../Common/AICore.Configurations/) | Owns runtime JSON, its shared loader, typed runtime settings, and the sample clothing catalog | None |
| [`Contracts`](../Common/AICore.Contracts/) | Shares REST and hub routes, DTOs, chat error codes, and the versioned extraction result | None |
| [`Localization`](../Common/AICore.Localization/) | Provides neutral English and translated RESX resources | None |
| [`Console`](../Tools/AICore.Console/) | Interactive client that discovers the active module and invokes chat | Contracts, Localization, Configurations |
| [`Benchmark`](../Tools/AICore.Benchmark/) | Benchmark CLI, workload runner, scoring, and reporting | Contracts, Configurations |
| [`MCP`](../Tools/AICore.MCP/) | stdio tool adapter for the benchmark service | Benchmark |

The arrows below represent direct project references.

```mermaid
flowchart TD
    API["AICore.API"] --> Modules["AICore.Modules"]
    API --> Business["AICore.BusinessLogic"]
    API --> LLM["AICore.LLMClients"]
    API --> Elastic["AICore.Elasticsearch"]
    API --> Config["AICore.Configurations"]
    API --> Contracts["AICore.Contracts"]
    API --> Locale["AICore.Localization"]
    Modules --> Business
    Modules --> Domain["AICore.Domain"]
    Modules --> Contracts
    Business --> Contracts
    LLM --> Modules
    Elastic --> Business
    Console["AICore.Console"] --> Config
    Console --> Contracts
    Console --> Locale
    MCP["AICore.MCP"] --> Bench["AICore.Benchmark"]
    Bench --> Config
    Bench --> Contracts
```

`AICore.Configurations` is under `Common` in the solution and the checkout. API, Console, and Benchmark reference it directly. The MCP host receives it through Benchmark. Common projects provide shared configuration, wire contracts, and UI resources. Module selection options remain in Application, and LLM connection options remain in Infrastructure. See the [configuration file and packaging inventory](configuration.md#file-locations).

The API composition root wires the active connection to the Infrastructure factory and binds the BusinessLogic `IClothingProductSearch` port to the Elasticsearch adapter. The factory selects and constructs `OllamaClient` or `OpenAiClient`. [ServiceRegistration](../Presentation/AICore.API/DependencyInjection/ServiceRegistration.cs) · [LLMClientFactory](../Infrastructure/AICore.LLMClients/Clients/LLMClientFactory.cs) The explicit [catalog import command](getting-started.md#import-the-clothing-catalog) uses the same singleton Elastic client as search. Console and Benchmark share DTOs with the API and use HTTP and SignalR to communicate across the process boundary.

## Startup and request execution

[`ApiStartup`](../Presentation/AICore.API/Startup/ApiStartup.cs) starts the web host or dispatches an administrative command. [`ServiceRegistration`](../Presentation/AICore.API/DependencyInjection/ServiceRegistration.cs) coordinates dependency injection for both paths. The catalog import uses only the Elasticsearch client and its settings. ChatGPT sign-in and sign-out use the authentication client. Model discovery also resolves the configured active connection.

1. The API loads the shared settings, validates the module and connection files, and resolves the active module and its connection. The same selection supplies the metadata endpoint and the chat execution path.
2. The console reads the selected module, provider, and model from the API when it opens its menu. The chat request carries prompt text. The API's startup selection controls where it is routed.
3. `ChatHub` establishes the request's correlation ID and invokes `PromptOrchestrator`. The orchestrator resolves the configured module by ID and passes it to `ChatFeature`, which maps the request to `ChatPrompt` and invokes the module.
4. Clothing Search extracts intent and conditions in one model call. Only a product-search result invokes `ClothingSearchPlugin` and `ClothingSearchFeature`. The feature checks model evidence, uses the BusinessLogic catalog rules for conflicts and canonical values, and calls the catalog port for facets and hits. The module returns the conversation reply, localized clarification, formatted hits, or `/extract` result.

The API handles transport-level failures and supplies the connection-abort token. [API diagnostics](configuration.md#api-diagnostics) describes the correlation scope and optional Sentry export. [API reference](api-reference.md) · [Complete chat sequence](ai/orchestration.md) · [AI modules](ai/modules.md) · [LLM providers](ai/llm-providers.md)

## Tooling boundaries

The benchmark uses the public API from a separate process. Its hosted run service owns scheduling, evaluation, local result storage, and shutdown. It evaluates ordinary chat and structured extraction. The MCP host exposes the same service over stdio, including tools for fixture lookup, failed-case inspection, and run comparison. Both entry points use the same [benchmark profiles and run lifecycle](benchmarking.md).
