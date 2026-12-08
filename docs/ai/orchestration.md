# Prompt Orchestration

At startup the API binds each configured module to its own `ILLMClient`. It passes the resulting list of `IChatModule` instances to `PromptOrchestrator` in `AICore.Modules`. The orchestrator selects a module from this list, constructs a domain `ChatPrompt`, and awaits the module's result with the caller's cancellation token. [ServiceRegistration](../../Presentation/AICore.API/DependencyInjection/ServiceRegistration.cs) · [PromptOrchestrator](../../Application/AICore.Modules/Orchestration/PromptOrchestrator.cs)

## Complete chat execution

```mermaid
sequenceDiagram
    participant UI as Console or Benchmark
    participant API as REST and SignalR API
    participant Orchestrator as PromptOrchestrator
    participant Module as ClothingSearchModule
    participant LLM as ClothingExtraction and ILLMClient
    participant Search as ClothingSearchPlugin
    participant Business as BusinessLogic catalog rules
    participant Elastic as Elasticsearch adapter
    UI->>API: GET /api/modules/active
    API-->>UI: ActiveModuleDto array
    UI->>API: SignalR Chat with ChatRequestDto
    API->>Orchestrator: ExecuteAsync with connection cancellation
    Orchestrator->>Module: ExecuteAsync with ChatPrompt
    Module->>LLM: Extract intent with system and user prompts
    LLM-->>Module: Validated intent envelope or clarification
    alt Product search
        Module->>Search: Search with input and intent
        Note over Search: Check evidence and explicit full catalog requests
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
        Note over Module: Return localized help or clarification
    end
    Module-->>Orchestrator: ChatResponseDto
    Orchestrator-->>API: ChatResponseDto
    API-->>UI: Response with CorrelationId
```

## Orchestrator execution

```mermaid
flowchart TD
    Call["ChatHub starts correlation scope"] --> Valid{"Prompt present"}
    Valid -->|No| Invalid["Return InvalidPrompt"]
    Valid -->|Yes| Execute["PromptOrchestrator.ExecuteAsync"]
    Execute --> Select{"Matching moduleId or sole module when omitted"}
    Select -->|No| Rejected["Return InvalidModule"]
    Select -->|Yes| Module["Build ChatPrompt and await the injected module"]
    Module --> Result["ChatHub adds the same correlation ID"]
```

Each entry in `ActiveModules.Chat` specifies a module and its connection. Startup resolves these bindings once. With one active module the caller can omit `moduleId`. With several active modules the caller selects one by ID for each invocation, including successive calls on the same connection. [Connection settings](../configuration.md#active-module-and-model-connection) · [LLM factory](llm-providers.md#connection-resolution)

On success the hub attaches a correlation ID. It maps invalid input, timeouts, and other failures to typed codes and propagates caller disconnect cancellation. The application returns localized text, formatted catalog results, or the `/extract` envelope in a single `ChatResponseDto`. [ChatHub](../../Presentation/AICore.API/Hubs/ChatHub.cs) · [SignalR contract](../api-reference.md#signalr-chat)
