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
| [`LLMClients`](../Infrastructure/AICore.LLMClients/) | Owns connection resolution, provider clients, and ChatGPT OAuth | Modules, Configurations |
| [`Elasticsearch`](../Infrastructure/AICore.Elasticsearch/) | Implements the BusinessLogic catalog contract and the startup seed for the dedicated demo index | BusinessLogic, Configurations |
| [`Configurations`](../Common/AICore.Configurations/) | Owns runtime JSON, its shared loader, and typed runtime settings | None |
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
    LLM --> Config
    Elastic --> Business
    Elastic --> Config
    Console["AICore.Console"] --> Config
    Console --> Contracts
    Console --> Locale
    MCP["AICore.MCP"] --> Bench["AICore.Benchmark"]
    Bench --> Config
    Bench --> Contracts
```

`AICore.Configurations` is under `Common` in the solution and the checkout. API, Console, Benchmark, LLMClients, and Elasticsearch reference it directly. The MCP host receives it through Benchmark. Common projects provide shared configuration, wire contracts, and UI resources. Module selection options remain in Application, and LLM connection options remain in Infrastructure. See the [configuration file and packaging inventory](configuration.md#file-locations).

The API composition root uses the Infrastructure factory to bind each active module's connection and binds the BusinessLogic `IClothingProductSearch` port to the Elasticsearch adapter. The factory selects and constructs `OllamaClient` or `OpenAiClient`. [ServiceRegistration](../Presentation/AICore.API/DependencyInjection/ServiceRegistration.cs) · [LLMClientFactory](../Infrastructure/AICore.LLMClients/Clients/LLMClientFactory.cs) The [startup seed](getting-started.md#prepare-the-dedicated-elasticsearch-instance) verifies the dedicated cluster and shares the singleton Elastic client with search. Console and Benchmark share DTOs with the API and use HTTP and SignalR to communicate across the process boundary.

## Startup and request execution

[`ApiStartup`](../Presentation/AICore.API/Startup/ApiStartup.cs) starts the web host or dispatches an administrative command. [`ServiceRegistration`](../Presentation/AICore.API/DependencyInjection/ServiceRegistration.cs) coordinates dependency injection for both paths. The web host waits for `SeedDataHostedService` before listening when Elasticsearch is enabled. ChatGPT sign-in and sign-out use the authentication client. Model discovery resolves the first active connection configured for ChatGPT OAuth.

1. The API loads shared settings and validates module IDs and connection references. The composition root creates each active module and its LLM client as host-lifetime services before the server starts. The metadata endpoint reports the same configuration.
2. The console reads active modules with their providers and models from the API and lets the user choose when several are available. The chat request carries a prompt and can specify a module ID.
3. `ChatHub` establishes the request's correlation ID and invokes `PromptOrchestrator`. The orchestrator selects from its injected modules, constructs a `ChatPrompt`, and invokes the module directly.
4. Clothing Search extracts intent and conditions in one model call. Only a product-search result invokes `ClothingSearchPlugin`. The plugin checks model evidence, uses the BusinessLogic catalog rules for conflicts and canonical values, and calls the catalog port for facets and hits. The module returns the conversation reply, localized clarification, formatted hits, or `/extract` result.

The API handles transport-level failures and supplies the connection-abort token. [API diagnostics](configuration.md#api-diagnostics) describes the correlation scope and optional Sentry export. [API reference](api-reference.md) · [Complete chat sequence](ai/orchestration.md) · [AI modules](ai/modules.md) · [LLM providers](ai/llm-providers.md)

## Tooling boundaries

The benchmark uses the public API from a separate process. Its hosted run service owns scheduling, evaluation, local result storage, and shutdown. It evaluates ordinary chat and structured extraction. The MCP host exposes the same service over stdio, including tools for fixture lookup, failed-case inspection, and run comparison. Both entry points use the same [benchmark profiles and run lifecycle](benchmarking.md).
