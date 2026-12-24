# AI Modules

Chat modules own task-specific prompt composition and execution. `IChatModule` exposes its ID, runtime settings, metadata, and `ExecuteAsync(ChatPrompt, SessionTurnContext?, CancellationToken)`, which returns a `ChatResponseDto`. The API wires the active modules at startup. [IChatModule](../../Application/AICore.Modules/Abstractions/IChatModule.cs) · [Orchestration](orchestration.md)

## Clothing Search

Legacy Clothing Search makes one model call for a conversation, product-search, or clarification intent. It uses the packaged Markdown system prompt. For an authenticated session turn, it adds session instructions to the prompt and receives the history actually passed to the model. The latest user message can revise earlier criteria. Compatible criteria can carry forward, and only user messages in the supplied context can ground filter evidence. [ClothingExtraction](../../Application/AICore.Modules/Modules/ClothingSearch/Extraction/ClothingExtraction.cs) · [Packaged prompt source](../../Application/AICore.Modules/Modules/ClothingSearch/Prompts/clothing-search.system-prompt.md) · [Stateful chat](../api-reference.md#stateful-signalr-chat)

The extraction parser checks the JSON envelope, intent and condition shape, and size limits. `ClothingSearchPlugin` verifies that the quoted evidence is present verbatim in a user message and supports the selected label. Its existing checks cover letter case, Unicode composition, common Hungarian accusative and size suffixes, negation, and ambiguous alternatives. For `Nem …, hanem …`, the plugin checks the rejected and requested values separately. BusinessLogic resolves duplicates, conflicting conditions, and canonical catalog values. [ClothingSearchPlugin](../../Application/AICore.Modules/Modules/ClothingSearch/Plugins/ClothingSearchPlugin.cs) · [BusinessLogic catalog rules](../../Application/AICore.BusinessLogic/Features/ClothingSearch/Catalog/ClothingCatalog.cs)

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

The catalog port reads complete facets from the verified Elasticsearch index. The searchable fields are product type, brand, audience, color, and size. The adapter applies exact required filters and exclusions, ranks by optional conditions, and returns up to 20 hits ordered by descending score and then product ID. It verifies the hit index and document ID and rejects partial, timed-out, or revision-changing queries. Conversation and clarification skip facet and product lookup. The module can still read the catalog revision for response metadata. [Search port](../../Application/AICore.BusinessLogic/Features/ClothingSearch/Catalog/IClothingProductSearch.cs) · [Elasticsearch adapter](../../Infrastructure/AICore.Elasticsearch/ClothingSearch/ClothingProductSearch.cs)

Ordinary chat appends a `TALÁLAT:` line to formatted matches or to the no-products message. Validation issues suppress product lookup. A known required field whose value is unsupported by the catalog can produce the same no-products text, so inspect the issue before inferring which path ran. The versioned `/extract` response exposes conditions, matching IDs, and typed validation issues separately. [Extraction result](../api-reference.md#signalr-chat) · [Search regression evidence](../engineering-guidelines.md#ai-and-search-regression-testing)

### Advanced clothing search

The v2 profile uses the same module, plugin, search port, and Elasticsearch adapter. Its packaged prompt asks for typed edits backed by quotes from the current user message. The backend verifies quote presence and the typed edit's shape, field, operator, value, and bounds. A newly introduced brand must occur in the quoted evidence using the existing label comparison. Previously validated brand values can carry forward in the same history, including when alternatives are added. A reset discards that earlier evidence. Other value and operator interpretations still depend on the model. The backend saves successful criteria and page data in the completed turn's metadata. [V2 system prompt](../../Application/AICore.Modules/Modules/ClothingSearch/Prompts/clothing-search-v2.system-prompt.md) · [Edit validation](../../Application/AICore.Modules/Modules/ClothingSearch/Plugins/ClothingSearchPlugin.cs)

The module supplies the current message and, for session-backed searches, criteria from the last successful search in the selected history. The Session store reads those criteria from the saved turn response, and the module checks the concrete index UUID before reusing them. Earlier rendered results and product variants stay outside the model input. Budget rotation can occur after prompt composition. In that case, the module rejects a search that would continue the original history's criteria after the model returns. [Session lifecycle](../architecture.md#local-session-lifecycle) · [V2 module](../../Application/AICore.Modules/Modules/ClothingSearch/ClothingSearchModule.cs)

Elasticsearch applies keyword alternatives, numeric ranges, and boolean filters to the family or nested variant where each field belongs. Full-text input uses Elasticsearch relevance on the name and description. Required variants, exclusions, and variant preferences are evaluated in the same nested query. The adapter returns the exact matched variants and uses the same eligibility filters for lowest and highest price sorting. Relevance, price, and rating use product ID to break ties. [Query translation](../../Infrastructure/AICore.Elasticsearch/ClothingSearch/AdvancedClothingQuery.cs) · [Elasticsearch nested queries](https://www.elastic.co/docs/reference/query-languages/query-dsl/query-dsl-nested-query)

The Console displays the server's formatted results. In a saved conversation, `/next` uses the last validated criteria in the selected history and advances only if the concrete index UUID and revision still match. An invalid edit or stale page leaves the previous successful search stored. An explicit new search starts fresh. [V2 API response](../api-reference.md#signalr-chat) · [Profile selection](../configuration.md#elasticsearch-clothing-catalog)

## Add a chat module

1. Implement `IChatModule` in `Application/AICore.Modules/Modules/`. Give the module a unique ID and keep its task-specific context and dependencies with its implementation.
2. Use `ILLMClient` for model calls. For calls that participate in session accounting, pass the session turn context and caller cancellation token through `LlmCallExecutor`. [Client contract](../../Application/AICore.Modules/Abstractions/ILLMClient.cs) · [Executor](../../Application/AICore.Modules/Orchestration/LlmCallExecutor.cs) · [AI engineering rules](../engineering-guidelines.md#ai-engineering-governance)
3. If the module uses a Markdown prompt, follow the existing `Modules/<Module>/Prompts/*.md` layout. The [Modules project](../../Application/AICore.Modules/AICore.Modules.csproj) marks matching prompts for build and publish copying. Verify the prompt in the API output before running the packaged module.
4. Register the module as a keyed `IChatModule` in [API dependency injection](../../Presentation/AICore.API/DependencyInjection/ServiceRegistration.cs), using the uppercase module ID as the key. Use the `ILLMClient` registered under that same key. Set its ID and a configured connection ID in [`ActiveModules.Chat`](../configuration.md#active-module-and-model-connection).
5. Restart the API, verify the module ID in [active-module metadata](../api-reference.md#rest-endpoints), and send a representative chat request.

The repository ships Clothing Search. Clients can omit `moduleId` when one module is active. When several modules are configured, clients select one for each invocation.
