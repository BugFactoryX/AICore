# AI Modules

Chat modules encapsulate task-specific prompt composition. [`IChatModule`](../../Application/IACore.Modules/Abstractions/IChatModule.cs) exposes an `Id` and `ExecuteAsync(ChatPrompt, CancellationToken)`, returning `ChatResponseDto`. [`PromptOrchestrator`](../../Application/IACore.Modules/Orchestration/PromptOrchestrator.cs) selects one registered module by the configured ID and delegates each chat invocation to it.

## Clothing Search

[`ClothingSearchModule`](../../Application/IACore.Modules/Modules/ClothingSearch/ClothingSearchModule.cs) reads its [system prompt](../../Application/IACore.Modules/Modules/ClothingSearch/Prompts/clothing-search.system-prompt.md) from the API output directory and gets catalog values from Elasticsearch. The model identifies required conditions, preferences, and exclusions. The [extraction code](../../Application/IACore.Modules/Modules/ClothingSearch/Extraction/ClothingExtraction.cs) checks request coverage, catalog values, and contradictions. It also checks whether text classified as context contains a recognized catalog value. The module forwards accepted typed conditions through [`IClothingProductSearch`](../../Application/IACore.Modules/Modules/ClothingSearch/Catalog/IClothingProductSearch.cs).

[`ClothingProductSearch`](../../Infrastructure/IACore.Elasticsearch/ClothingSearch/ClothingProductSearch.cs) applies exact filters and exclusions, and ranks products by optional conditions. It returns up to 20 products ordered by preference score and product ID and verifies that hits belong to the configured index. Ordinary chat formats the hits and writes a `TALÁLAT:` line. `/extract <request>` includes the product IDs in its versioned [extraction result](../api-reference.md#signalr-chat). Extraction issues suppress product lookup. A catalog value found in text marked as context requires clarification, including when that mention is an example. The [import command](../getting-started.md#import-the-clothing-catalog) supplies the demo products to the local index.

## Add a chat module

1. Implement `IChatModule` in `Application/IACore.Modules/Modules/`. Give the module a unique ID and keep its task-specific context and dependencies with its implementation.
2. Use [`ILLMClient`](../../Application/IACore.Modules/Abstractions/ILLMClient.cs) for a model call and pass the supplied cancellation token through asynchronous operations. The interface accepts a `LlmRequestDto` with a user prompt and a system prompt.
3. If the module uses a Markdown prompt, follow the existing `Modules/<Module>/Prompts/*.md` layout. The [Modules project](../../Application/IACore.Modules/IACore.Modules.csproj) marks matching prompts for build and publish copying. Verify the prompt in the API output before running the packaged module.
4. Register the module as a keyed `IChatModule` in [API dependency injection](../../Presentation/IACore.API/DependencyInjection/ServiceRegistration.cs), following the existing uppercase key convention. Set its ID and an enabled connection ID in [`ActiveModules.Chat`](../configuration.md#active-module-and-model-connection).
5. Restart the API, verify the module ID in [active-module metadata](../api-reference.md#rest-endpoints), and send a representative chat request.

The current host selects one module at startup. Each client invocation uses that selection.
