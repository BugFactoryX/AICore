# AI Modules

Chat modules encapsulate task-specific prompt composition. [`IChatModule`](../../Application/IACore.Modules/Abstractions/IChatModule.cs) exposes an `Id` and `ExecuteAsync(ChatPrompt, CancellationToken)`, returning `ChatResponseDto`. [`PromptOrchestrator`](../../Application/IACore.Modules/Orchestration/PromptOrchestrator.cs) selects one registered module by the configured ID and delegates each chat invocation to it.

## Clothing Search

[`ClothingSearchModule`](../../Application/IACore.Modules/Modules/ClothingSearch/ClothingSearchModule.cs) is the supplied demonstration module. For ordinary chat it reads a [packaged Markdown system prompt](../../Application/IACore.Modules/Modules/ClothingSearch/Prompts/clothing-search.system-prompt.md), adds the five fictional products from [`ClothingCatalog`](../../Application/IACore.Modules/Modules/ClothingSearch/Catalog/ClothingCatalog.cs), and returns the model text from `ILLMClient`.

The [structured extraction path](../../Application/IACore.Modules/Modules/ClothingSearch/Extraction/ClothingExtraction.cs) handles `/extract <request>`. The model returns ordered excerpts covering the request and distinguishes conditions from context such as examples. The module checks coverage, catalog values, and contradictions with directly attached cues such as `Adidas ne legyen`. It suppresses matches for incomplete or uncertain interpretations. The catalog applies validated conditions to the same products used by ordinary chat. The module serializes its versioned [extraction result](../api-reference.md#signalr-chat) into the chat response. The [benchmark profiles](../benchmarking.md#profile-and-dataset) evaluate the two paths separately.

## Add a chat module

1. Implement `IChatModule` in `Application/IACore.Modules/Modules/`. Give the module a unique ID and keep its task-specific context and dependencies with its implementation.
2. Use [`ILLMClient`](../../Application/IACore.Modules/Abstractions/ILLMClient.cs) for a model call and pass the supplied cancellation token through asynchronous operations. The interface accepts a `LlmRequestDto` with a user prompt and a system prompt.
3. If the module uses a Markdown prompt, follow the existing `Modules/<Module>/Prompts/*.md` layout. The [Modules project](../../Application/IACore.Modules/IACore.Modules.csproj) copies prompts matching that layout to build and publish outputs.
4. Register the module as a keyed `IChatModule` in [API dependency injection](../../Presentation/IACore.API/DependencyInjection/ServiceRegistration.cs), following the existing uppercase key convention. Set its ID and an enabled connection ID in [`ActiveModules.Chat`](../configuration.md#active-module-and-model-connection).
5. Restart the API, verify the module ID in [active-module metadata](../api-reference.md#rest-endpoints), and send a representative chat request.

The current host selects one module at startup. Each client invocation uses that selection.
