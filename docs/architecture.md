# Architecture

AICore uses an ASP.NET Core API as its composition root. The console and benchmark runner reach it through the shared network contracts. Chat execution stays in the application, and provider-specific requests stay in Infrastructure.

## Project dependencies

The solution contains 14 projects across seven solution folders matching the physical project directories. The last column lists direct solution project references. Each name is prefixed with `AICore.` in the solution.

| Project | Responsibility | References |
| --- | --- | --- |
| [`API`](../Presentation/AICore.API/) | REST controllers, SignalR hub, and dependency injection | BusinessLogic, Modules, Contracts, Localization, Elasticsearch, LLMClients, Configurations, Sessions |
| [`BusinessLogic`](../Application/AICore.BusinessLogic/) | Owns deterministic clothing catalog rules, models, and the product-search contract | Contracts |
| [`Modules`](../Application/AICore.Modules/) | Owns prompt orchestration, model-call execution, AI features, intent extraction, and the Clothing Search plugin | BusinessLogic, Contracts, Domain, Sessions |
| [`Domain`](../Domain/AICore.Domain/) | Owns `ChatPrompt` and rejects blank prompt text | None |
| [`LLMClients`](../Infrastructure/AICore.LLMClients/) | Owns connection resolution, provider clients, and ChatGPT OAuth | Modules, Configurations |
| [`Elasticsearch`](../Infrastructure/AICore.Elasticsearch/) | Implements the BusinessLogic legacy and advanced catalog operations and owns the typed startup seed for each approved catalog profile | BusinessLogic, Configurations |
| [`Configurations`](../Common/AICore.Configurations/) | Owns runtime JSON, its shared loader, and typed runtime settings | None |
| [`Contracts`](../Common/AICore.Contracts/) | Shares REST and hub routes, DTOs, chat error codes, and the versioned extraction result | None |
| [`Localization`](../Common/AICore.Localization/) | Provides neutral English and translated RESX resources | None |
| [`Sessions`](../Common/AICore.Sessions/) | Owns session lifecycle, hierarchical history, turns, model-call accounting, SQLite storage, and session DI | Configurations, Contracts |
| [`Console`](../Tools/AICore.Console/) | Interactive client that discovers modules, manages saved sessions over REST, and sends stateful chat over SignalR | Contracts, Localization, Configurations |
| [`Benchmark`](../Tools/AICore.Benchmark/) | Benchmark CLI, workload runner, scoring, and reporting | Contracts, Configurations |
| [`MCP`](../Tools/AICore.MCP/) | stdio tool adapter for the benchmark service | Benchmark |
| [`Tests`](../Tests/AICore.Tests/) | Session, API, provider, Console, catalog, Benchmark, and MCP tests using isolated data | API, Sessions, Console, Benchmark, MCP |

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
    API --> Sessions["AICore.Sessions"]
    Modules --> Business
    Modules --> Domain["AICore.Domain"]
    Modules --> Contracts
    Modules --> Sessions
    Business --> Contracts
    Sessions --> Contracts
    Sessions --> Config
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
    Tests["AICore.Tests"] --> API
    Tests --> Sessions
    Tests --> Console
    Tests --> Bench
    Tests --> MCP
```

`AICore.Configurations` is under `Common` in the solution and the checkout. API, Console, Benchmark, LLMClients, Elasticsearch, and Sessions reference it directly. The MCP host receives it through Benchmark. Common projects provide shared configuration, wire contracts, UI resources, and session management. Module selection options remain in Application, and LLM connection options remain in Infrastructure. See the [configuration file and packaging inventory](configuration.md#file-locations).

The API composition root uses the Infrastructure factory to bind each active module's connection and binds the BusinessLogic `IClothingProductSearch` port to the Elasticsearch adapter. The factory selects and constructs `OllamaClient` or `OpenAiClient`. [ServiceRegistration](../Presentation/AICore.API/DependencyInjection/ServiceRegistration.cs) · [LLMClientFactory](../Infrastructure/AICore.LLMClients/Clients/LLMClientFactory.cs) The [startup seed](getting-started.md#prepare-the-dedicated-elasticsearch-instance) verifies the dedicated cluster and shares the singleton Elastic client with search. Console and Benchmark share DTOs with the API and use HTTP and SignalR to communicate across the process boundary.

## Startup and request execution

[`ApiStartup`](../Presentation/AICore.API/Startup/ApiStartup.cs) starts the web host or dispatches an administrative command. [`ServiceRegistration`](../Presentation/AICore.API/DependencyInjection/ServiceRegistration.cs) coordinates dependency injection for both paths. The web host waits for `SeedDataHostedService` before listening when Elasticsearch is enabled. ChatGPT sign-in and sign-out use the authentication client. Model discovery resolves the first active connection configured for ChatGPT OAuth.

The API binds configured routes and owns correlation, authentication, and transport cancellation. Modules select the active module for the request, execute its prompt, and return a typed response to the API. See the [request flow](ai/orchestration.md#complete-chat-execution) and [diagnostics](configuration.md#api-diagnostics).

### Catalog and contract boundaries

`AICore.Contracts` owns the shared chat, extraction, and session DTOs. Domain owns `ChatPrompt`. Application owns the provider-independent model request and response, the extraction intent, and the typed session turn context. The Clothing Search plugin checks evidence and applies the BusinessLogic catalog rules before querying through `IClothingProductSearch`. The Elasticsearch adapter translates the resulting conditions into queries and checks source, completeness, and catalog revision. [Clothing Search validation](ai/modules.md#clothing-search) · [Provider contract](ai/llm-providers.md#component-inventory)

## Local session lifecycle

The API composition root calls `AddSessions` to register the session service, validate its options, and bind `ISessionStore` to the Sessions project's internal SQLite adapter. The API registers its own HTTP access policy and validates the selected scope's local key before initializing the store. Initialization takes the database lease, checks the schema, and marks any remaining pending turns as interrupted before the server listens. [Session registration](../Common/AICore.Sessions/DependencyInjection/SessionRegistration.cs) · [API access registration](../Presentation/AICore.API/Sessions/SessionAccessRegistration.cs)

The session controller authorizes loopback clients with the scope's key and calls `SessionService`. The SQLite adapter commits session, turn, and message changes transactionally. A session can contain several typed sub-histories and model routes. Usage aggregates over the whole session or one history, with independent reported and estimated tokens and separate costs by currency.

The Console holds the selected history and pages of entries obtained from the session endpoints. The storage and context policy run in the API. The Console identifies itself as an interactive client and reconciles interrupted invocations by reading the stored turn over REST. [Console controls](getting-started.md#use-the-console-chat)

For a stateful turn, `ChatHub` verifies the scope's bearer key. `PromptOrchestrator` selects the registered module, admits the turn once, and persists the original user message. The module passes the typed turn context to `LlmCallExecutor`. The executor selects the recent completed pairs, estimates input and output, and reserves the applicable session and branch limits in the same SQLite write transaction. If a branch needs rotation, the pending turn and its user entry move to a new child in that transaction. The session-wide ledger still includes the previous branch.

The executor sends one model request and settles its reservation from the provider's usage or the conservative estimate. The module validates extracted conditions and renders the reply. The orchestrator stores the final turn and the original response with its runtime revision and correlation ID. On lock contention, SQLite allows up to three settlement or completion attempts with the same call or request identity and payload. The remaining finalization time limits each driver's lock wait in whole seconds. The application checks the deadline at transaction boundaries, so an in-flight synchronous call can finish after the deadline. After a commit error, up to two read-only attempts check for a matching stored outcome. If that check ends with a storage error, the caller can still read a committed outcome later. [Stateful chat contract](api-reference.md#stateful-signalr-chat)

On restart, SQLite recovery marks pending turns as interrupted and outstanding reservations as uncertain. Repeating the original chat request returns the stored turn outcome under the existing replay rules. Recovery can return a response once its completion transaction has committed. [Session REST endpoints](api-reference.md#session-rest-endpoints) · [Session storage and access](configuration.md#session-storage-and-access)

## Tooling boundaries

The benchmark uses the public API from a separate process. Its run service owns scheduling, evaluation, local result storage, and shutdown. The Legacy extraction profile uses stateless `/extract`. V2 profiles use stateful turns with isolated Benchmark sessions for one-turn searches and follow-up conversations. The MCP host exposes the same run service over stdio for profile discovery, execution, and saved results. [Benchmark profiles and run lifecycle](benchmarking.md)
