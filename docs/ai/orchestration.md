# Prompt Orchestration

The API binds each configured module to an `ILLMClient` at startup. `PromptOrchestrator` selects the module from the registered list and executes it through `IChatModule`. The hub supplies the correlation ID and connection-abort token. [Composition root](../../Presentation/AICore.API/DependencyInjection/ServiceRegistration.cs) · [Orchestrator](../../Application/AICore.Modules/Orchestration/PromptOrchestrator.cs)

## Complete chat execution

```mermaid
sequenceDiagram
    participant Client as REST and SignalR client
    participant Hub as ChatHub
    participant Orchestrator as PromptOrchestrator
    participant Sessions as AICore.Sessions
    participant Module as Clothing Search
    participant Executor as LlmCallExecutor
    participant Provider as ILLMClient
    participant Catalog as Catalog rules and search port
    Client->>Hub: Chat with ChatRequestDto
    Hub->>Orchestrator: Request and correlation ID
    opt Authenticated session request
        Orchestrator->>Sessions: Admit turn or retrieve prior outcome
    end
    Orchestrator->>Module: ChatPrompt and optional SessionTurnContext
    Module->>Executor: LlmRequestDto
    opt Admitted session turn
        Executor->>Sessions: Select history and reserve usage
    end
    Executor->>Provider: Effective model request
    Provider-->>Executor: Text and optional usage
    opt Admitted session turn
        Executor->>Sessions: Settle model call
    end
    Executor-->>Module: Model output and supplied history
    Note over Module: Parse and validate the intent envelope
    opt Product-search intent
        Module->>Catalog: Validate evidence and resolve catalog matches
        Catalog-->>Module: Typed conditions, issues, and hits
    end
    Module-->>Orchestrator: ChatResponseDto
    opt Admitted session turn
        Orchestrator->>Sessions: Persist terminal outcome
    end
    Orchestrator-->>Hub: Chat response
    Hub-->>Client: Response and correlation ID
```

The diagram follows a newly admitted request. A replay returns the recorded receipt, response, or pending state from admission. [Stateful chat contract](../api-reference.md#stateful-signalr-chat)

## Orchestrator execution

With one active module the caller can omit `moduleId`. With several active modules, select a configured ID for each invocation. Stateless chat passes the current prompt with a null session context. Stateful chat requires the scope credential and passes a typed turn context after admission. The legacy model path uses recent complete user and assistant pairs within the context and budget limits. V2 clothing search supplies its validated criteria for the selected history and the current prompt. Both model paths use the same executor and accounting. [Connection settings](../configuration.md#active-module-and-model-connection) · [Local session lifecycle](../architecture.md#local-session-lifecycle)

Clothing Search loads the packaged Markdown for each model call. The module parses the returned text and renders help, clarification, product results, or the `/extract` envelope. Its response revision uses the effective prompt and includes the catalog revision when available. A v2 `/next` turn uses the stored search and the same catalog revision without reserving or executing a model call. [Clothing Search](modules.md#clothing-search) · [ChatHub](../../Presentation/AICore.API/Hubs/ChatHub.cs) · [SignalR contract](../api-reference.md#signalr-chat)
