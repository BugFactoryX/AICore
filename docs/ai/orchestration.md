# Prompt Orchestration

`PromptOrchestrator` and `ChatFeature` live in `AICore.Modules`. The API supplies the active module options and a resolver for keyed `IChatModule` registrations. The resolver runs inside the invocation after the hub opens its correlation scope. `ChatFeature` maps `ChatRequestDto` to the domain's `ChatPrompt` and awaits the selected module. [PromptOrchestrator](../../Application/AICore.Modules/Orchestration/PromptOrchestrator.cs) · [ChatFeature](../../Application/AICore.Modules/Features/Chat/ChatFeature.cs) · [ServiceRegistration](../../Presentation/AICore.API/DependencyInjection/ServiceRegistration.cs)

## Complete chat execution

```mermaid
sequenceDiagram
    participant UI as Console or Benchmark
    participant API as REST and SignalR API
    participant Orchestrator as PromptOrchestrator
    participant Feature as ChatFeature
    participant Module as ClothingSearchModule
    participant LLM as ClothingExtraction and ILLMClient
    participant Search as Plugin and ClothingSearchFeature
    participant Business as BusinessLogic catalog rules
    participant Elastic as Elasticsearch adapter
    UI->>API: GET /api/modules/active
    API-->>UI: ActiveModuleDto array
    UI->>API: SignalR Chat with ChatRequestDto
    API->>Orchestrator: ExecuteAsync with connection cancellation
    Orchestrator->>Feature: Dispatch with selected IChatModule
    Feature->>Module: ExecuteAsync with ChatPrompt
    Module->>LLM: Extract intent with system and user prompts
    LLM-->>Module: Validated intent envelope or clarification
    alt Product search
        Module->>Search: Search with input and intent
        Search->>Business: Reject duplicate or conflicting conditions
        opt Filtered search without validation issues
            Search->>Elastic: Read facets through the catalog port
            Elastic-->>Search: Typed catalog values
            Search->>Business: Resolve canonical catalog conditions
        end
        opt Search without validation issues
            Search->>Elastic: Find matching products through the catalog port
            Elastic-->>Search: Typed product hits
        end
        Search-->>Module: Extraction and products
    else Conversation or clarification
        Note over Module: Use the model reply or localized clarification
    end
    Module-->>API: ChatResponseDto through feature and orchestrator
    API-->>UI: Response with CorrelationId
```

## Orchestrator execution

```mermaid
flowchart TD
    Call["ChatHub starts correlation scope"] --> Valid{"Prompt present"}
    Valid -->|No| Invalid["Return InvalidPrompt"]
    Valid -->|Yes| Execute["PromptOrchestrator.ExecuteAsync"]
    Execute --> Key["Resolve keyed IChatModule from active module ID"]
    Key --> Factory["DI resolves the configured connection for the module"]
    Factory --> Map["ChatFeature maps the request to ChatPrompt"]
    Map --> Module["Await IChatModule.ExecuteAsync with cancellation"]
    Module --> Result["ChatHub adds the same correlation ID"]
```

`ActiveModules.Chat` accepts exactly one configured module and connection. The orchestrator uses that selection on each invocation. It does not choose providers, route from prompt text, invoke multiple LLMs in sequence, or perform runtime fallback. The factory uses the configured connection when dependency injection creates the module's extraction component. [Connection settings](../configuration.md#active-module-and-model-connection) · [LLM factory](llm-providers.md#connection-resolution)

On success the hub attaches a correlation ID. It maps invalid input, timeouts, and other failures to typed codes and propagates caller disconnect cancellation. The provider text or `/extract` result returns as a single `ChatResponseDto`. [ChatHub](../../Presentation/AICore.API/Hubs/ChatHub.cs) · [SignalR contract](../api-reference.md#signalr-chat)
