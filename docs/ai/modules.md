# AI Modules

Chat modules encapsulate task-specific prompt composition and AI execution. `IChatModule` exposes an `Id` and `ExecuteAsync(ChatPrompt, CancellationToken)`, returning `ChatResponseDto`. `PromptOrchestrator` receives the active modules at startup and invokes the selected module directly. [IChatModule](../../Application/AICore.Modules/Abstractions/IChatModule.cs) · [Orchestration](orchestration.md)

## Clothing Search

[`ClothingExtraction`](../../Application/AICore.Modules/Modules/ClothingSearch/Extraction/ClothingExtraction.cs) reads its [system prompt](../../Application/AICore.Modules/Modules/ClothingSearch/Prompts/clothing-search.system-prompt.md) from the API output. One model call returns a typed conversation, product-search, or clarification intent and any requested conditions. The model receives only the system prompt and user request. Product-search intent invokes [`ClothingSearchPlugin`](../../Application/AICore.Modules/Modules/ClothingSearch/Plugins/ClothingSearchPlugin.cs), which validates the model's evidence and returns the extraction and search hits to the module. The BusinessLogic `ClothingCatalog` checks duplicates, conflicts, and canonical catalog values. The `IClothingProductSearch` port reads facets and products through its Elasticsearch implementation. The application renders localized help and clarification without accessing the catalog. Only a validated search can produce product IDs. [BusinessLogic catalog rules](../../Application/AICore.BusinessLogic/Features/ClothingSearch/Catalog/ClothingCatalog.cs) · [Search port](../../Application/AICore.BusinessLogic/Features/ClothingSearch/Catalog/IClothingProductSearch.cs)

Catalog evidence must quote the input verbatim and carry the selected label. Matching handles letter case, Unicode composition, common Hungarian accusative endings, and size forms such as `XL-es`. A missing known label or an uncertain mapping prompts clarification. Explicit alternatives marked by `vagy`, `or`, or `или` prompt clarification. For the Hungarian form `Nem …, hanem …`, the plugin checks the rejected and requested values separately.

A full-catalog request must match an application-recognized phrase, such as `Mutasd az összes terméket`, `A teljes katalógust kérem`, `Show all products`, or `Покажи все товары`. Phrase matching ignores case and trailing sentence punctuation. [ClothingSearchPlugin](../../Application/AICore.Modules/Modules/ClothingSearch/Plugins/ClothingSearchPlugin.cs)

```mermaid
flowchart LR
    subgraph Modules["AICore.Modules"]
        Extraction["Intent and evidence extraction"] --> Module["ClothingSearchModule"]
        Module -->|Product-search intent| Plugin["ClothingSearchPlugin"]
    end
    subgraph Business["AICore.BusinessLogic"]
        Rules["ClothingCatalog rules"]
        Port["IClothingProductSearch"]
    end
    Plugin --> Rules
    Plugin -->|Facets and product lookup| Port
    Adapter["Elasticsearch ClothingProductSearch"] -.->|Implements| Port
```

[`ClothingProductSearch`](../../Infrastructure/AICore.Elasticsearch/ClothingSearch/ClothingProductSearch.cs) applies exact filters and exclusions, and ranks products by optional conditions. It returns up to 20 products ordered by preference score and product ID and verifies that hits belong to the configured index. Ordinary chat formats the hits and writes a `TALÁLAT:` line. `/extract <request>` includes the product IDs in its versioned [extraction result](../api-reference.md#signalr-chat). Extraction issues suppress product lookup. The [startup seed](../getting-started.md#prepare-the-dedicated-elasticsearch-instance) supplies the demo products to an empty dedicated index.

## Add a chat module

1. Implement `IChatModule` in `Application/AICore.Modules/Modules/`. Give the module a unique ID and keep its task-specific context and dependencies with its implementation.
2. Use [`ILLMClient`](../../Application/AICore.Modules/Abstractions/ILLMClient.cs) for a model call and pass the supplied cancellation token through asynchronous operations. The interface accepts a `LlmRequestDto` with a user prompt and a system prompt.
3. If the module uses a Markdown prompt, follow the existing `Modules/<Module>/Prompts/*.md` layout. The [Modules project](../../Application/AICore.Modules/AICore.Modules.csproj) marks matching prompts for build and publish copying. Verify the prompt in the API output before running the packaged module.
4. Register the module as a keyed `IChatModule` in [API dependency injection](../../Presentation/AICore.API/DependencyInjection/ServiceRegistration.cs), using the uppercase module ID as the key. Use the `ILLMClient` registered under that same key. Set its ID and a configured connection ID in [`ActiveModules.Chat`](../configuration.md#active-module-and-model-connection).
5. Restart the API, verify the module ID in [active-module metadata](../api-reference.md#rest-endpoints), and send a representative chat request.

The repository ships Clothing Search. Clients can omit `moduleId` when one module is active. When several modules are configured, clients select one for each invocation.
