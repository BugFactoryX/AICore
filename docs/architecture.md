# Architecture

AICore uses an ASP.NET Core API as its composition root. The console and benchmark runner reach it through the shared network contracts. Chat execution stays in the application, and provider-specific requests stay in Infrastructure.

## Project dependencies

The last column lists direct solution project references. Each name is prefixed with `AICore.` in the solution. The six solution folders match the physical project directories.

| Project | Responsibility | References |
| --- | --- | --- |
| [`API`](../Presentation/AICore.API/) | REST controllers, SignalR hub, and dependency injection | BusinessLogic, Modules, Contracts, Localization, Elasticsearch, LLMClients, Configurations |
| [`BusinessLogic`](../Application/AICore.BusinessLogic/) | Maps chat requests into the domain and invokes the orchestrator | Modules, Contracts, Domain |
| [`Modules`](../Application/AICore.Modules/) | Owns module and LLM interfaces, orchestration, and the Clothing Search extraction and search contracts | Contracts, Domain |
| [`Domain`](../Domain/AICore.Domain/) | Owns `ChatPrompt` and rejects blank prompt text | None |
| [`LLMClients`](../Infrastructure/AICore.LLMClients/) | Implements provider adapters and contains the ChatGPT authentication components | Modules |
| [`Elasticsearch`](../Infrastructure/AICore.Elasticsearch/) | Implements clothing search, facets, and explicit catalog import using the shared Elastic client | Modules |
| [`Configurations`](../Common/AICore.Configurations/) | Owns runtime JSON, its shared loader, typed runtime settings, and the sample clothing catalog | None |
| [`Contracts`](../Common/AICore.Contracts/) | Shares REST and hub routes, DTOs, chat error codes, and the versioned extraction result | None |
| [`Localization`](../Common/AICore.Localization/) | Provides neutral English and translated RESX resources | None |
| [`Console`](../Tools/AICore.Console/) | Interactive client that discovers the active module and invokes chat | Contracts, Localization, Configurations |
| [`Benchmark`](../Tools/AICore.Benchmark/) | Benchmark CLI, workload runner, scoring, and reporting | Contracts, Configurations |
| [`MCP`](../Tools/AICore.MCP/) | stdio tool adapter for the benchmark service | Benchmark |

`AICore.Configurations` is under `Common` in the solution and the checkout. API, Console, and Benchmark reference it directly. The MCP host receives it through Benchmark. Common projects provide shared configuration, wire contracts, and UI resources. Module selection options remain in Application, and LLM connection options remain in Infrastructure. See the [configuration file and packaging inventory](configuration.md#file-locations).

The API [composition root](../Presentation/AICore.API/DependencyInjection/ServiceRegistration.cs) selects `OllamaClient` or `OpenAiClient` for `ILLMClient` from the active connection and binds `IClothingProductSearch` to `ClothingProductSearch`. The explicit [catalog import command](getting-started.md#import-the-clothing-catalog) uses the same singleton Elastic client as search. Console and Benchmark share DTOs with the API and use HTTP and SignalR to communicate across the process boundary.

## Startup and request execution

[`ApiStartup`](../Presentation/AICore.API/Startup/ApiStartup.cs) starts the web host or dispatches an administrative command. [`ServiceRegistration`](../Presentation/AICore.API/DependencyInjection/ServiceRegistration.cs) coordinates dependency injection for both paths. The catalog import uses only the Elasticsearch client and its settings. ChatGPT sign-in and sign-out use the authentication client. Model discovery also resolves the configured active connection.

1. The API loads the shared settings, validates the module and connection files, and resolves the active module and its connection. The same selection supplies the metadata endpoint and the chat execution path.
2. The console reads the selected module, provider, and model from the API when it opens its menu. The chat request carries prompt text. The API's startup selection controls where it is routed.
3. `ChatFeature` maps the request to `ChatPrompt`. `PromptOrchestrator` resolves the configured implementation by ID and delegates to it through `IChatModule`.
4. Clothing Search reads catalog field values from Elasticsearch and supplies them to `ILLMClient`. The module validates the extracted conditions, sends them to the search adapter, and formats the hits for ordinary chat or `/extract`. The composition root supplies the clarification text in the configured API culture.

The API handles transport-level failures and supplies the connection-abort token. See the [API reference](api-reference.md) for wire contracts, the [module guide](ai/modules.md) for prompt composition, and the [provider guide](ai/llm-providers.md) for adapter behavior.

## Tooling boundaries

The benchmark uses the public API from a separate process. Its hosted run service owns scheduling, evaluation, local result storage, and shutdown. It evaluates ordinary chat and structured extraction. The MCP host exposes the same service over stdio, including tools for fixture lookup, failed-case inspection, and run comparison. Both entry points use the same [benchmark profiles and run lifecycle](benchmarking.md).
