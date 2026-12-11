# AICore.Modules instructions

Apply the [root instructions](../../AGENTS.md) for all changes in this project.

- For changes to module execution, trace `IChatModule`, `PromptOrchestrator`, and `LlmCallExecutor`. Check the stateless call and, where affected, the session-backed call. [Orchestration](../../docs/ai/orchestration.md)
- For prompt or extraction work, check the prompt copied to the API output and the application parser together. Clothing Search adds session instructions when a turn context is present. Use [Clothing Search](../../docs/ai/modules.md#clothing-search) and the [AI engineering rules](../../docs/engineering-guidelines.md#ai-engineering-governance).
- When an intent or validation change affects catalog outcomes, apply [SEARCH-008](../../docs/engineering-guidelines.md#search-008-change-control).
