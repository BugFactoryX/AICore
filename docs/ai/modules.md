# AI Modules

Chat modules encapsulate task-specific prompt composition. [`IChatModule`](../../Application/IACore.Modules/Abstractions/IChatModule.cs) exposes an `Id` and `ExecuteAsync(ChatPrompt, CancellationToken)`, returning `ChatResponseDto`. [`PromptOrchestrator`](../../Application/IACore.Modules/Orchestration/PromptOrchestrator.cs) selects one registered module by the configured ID and delegates each chat invocation to it.

## Clothing Search

[`ClothingSearchModule`](../../Application/IACore.Modules/Modules/ClothingSearch/ClothingSearchModule.cs) is the supplied demonstration module. It reads a [packaged Markdown system prompt](../../Application/IACore.Modules/Modules/ClothingSearch/Prompts/clothing-search.system-prompt.md) and appends the five fictional products from [`ClothingSearchPlugin`](../../Application/IACore.Modules/Modules/ClothingSearch/Plugins/ClothingSearchPlugin.cs). The plug-in supplies static context before the model call. The module sends that context and the user prompt through `ILLMClient` and returns the model text.

The demo shows a module with its own task instructions and data. Its catalogue is embedded in code, and its system prompt asks the model to answer in the user's language. The [benchmark evaluator](../benchmarking.md#profile-and-dataset) separately scores replies to the benchmark cases that request a structured result line.

## Add a chat module

1. Implement `IChatModule` in `Application/IACore.Modules/Modules/`. Give the module a unique ID and keep its task-specific context and dependencies with its implementation.
2. Use [`ILLMClient`](../../Application/IACore.Modules/Abstractions/ILLMClient.cs) for a model call and pass the supplied cancellation token through asynchronous operations. The interface accepts a `LlmRequestDto` with a user prompt and a system prompt.
3. If the module uses a Markdown prompt, follow the existing `Modules/<Module>/Prompts/*.md` layout. The [Modules project](../../Application/IACore.Modules/IACore.Modules.csproj) copies prompts matching that layout to build and publish outputs.
4. Register the module as a keyed `IChatModule` in [API dependency injection](../../Presentation/IACore.API/DependencyInjection/ServiceRegistration.cs), following the existing uppercase key convention. Set its ID and an enabled connection ID in [`ActiveModules.Chat`](../configuration.md#active-module-and-model-connection).
5. Restart the API, verify the module ID in [active-module metadata](../api-reference.md#rest-endpoints), and send a representative chat request.

The current host selects one module at startup. Each client invocation uses that selection.
