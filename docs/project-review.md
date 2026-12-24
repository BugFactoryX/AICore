# Historical project review and refactoring report

This report records the review from 2026-12-21 to 2026-12-24, starting at revision `c7b5f46`. The findings, test totals and profile counts describe that review. See the [benchmark guide](benchmarking.md#profile-and-dataset) for the current profiles.

This report records the requested repository-wide STRICT review. The normative rules remain in [AGENTS.md](../AGENTS.md) and the [engineering guidelines](engineering-guidelines.md). The three attached governance research reports were consulted for their recommendations on scoped instructions, risk-based review and technical enforcement. The repository instructions and the developer's request govern execution. The examples and commands in the PDFs serve as research material.

**Executive summary.** At the time of the review, local `main` and `origin/main` pointed to `9d05f23`. The review covered the entire solution, resolved 16 findings, and reorganized authentication, session handling and related tests. The approved search, accounting and evaluator fixes have regression coverage. Windows Debug, Windows Release and Linux Release each passed all 169 tests. Section 9 records the remaining approval and live environment requirements.

## 1. Initial project state

- The branch was `main`, tracking `origin/main`, with an empty index and working-tree diff. No pre-existing user edits required preservation.
- The solution targets .NET 10 across 14 projects. The initial SDK was 11.0.100 with .NET 10.0.15 runtimes. The developer confirmed the active checkout as the project root.
- There were 278 tracked files, including 220 C# files. Source, project references, runtime JSON and packaged fixtures were inventoried before source changes. The executable paths use local data, loopback HTTP/SignalR, a selected Elasticsearch index and an explicitly configured provider.
- The sandboxed .NET CLI could not initialize its telemetry registry access or MSBuild server. With approved execution outside that restriction, `dotnet restore AICore.sln --disable-build-servers -m:1` succeeded and `dotnet test AICore.sln -c Release --no-restore --disable-build-servers -m:1` built the solution and passed all 121 tests. No test was skipped.
- `LocalDataAccess.cs` validates private files for AICore. The external data roots, credentials, real catalog instances, `.git`, `.codex`, and generated build output are outside the source-edit scope.

## 2. Execution plan and approvals

Proceed feature by feature through the owning layer using the existing projects and wire contracts. Each change includes focused build or test evidence, reference checks and diff review. The order is provider transport and configuration, session accounting, catalog integrity, benchmark storage and tooling, and feature-local folder organization. Finish with the full solution build, test suite and a second review.

The structural plan keeps the current application, domain, infrastructure, common, presentation and tools project boundaries. Group provider-internal ChatGPT OAuth implementation files under their provider's authentication area, place API session-specific infrastructure under `Sessions`, and place Console chat and session clients with their feature. Public CLR contracts stay in their existing namespaces. Existing prompt, fixture, runtime configuration and published resource paths are part of the compatibility checks. Reverting the individual working-tree changes restores the previous physical layout or logic without a data migration.

The developer explicitly approved the following higher-impact units during this review.

| Approved unit | Scope and acceptance condition |
| --- | --- |
| Session token accounting | Ensure the counted usage is at least the known provider token quantity, including legacy rows, using the existing SQLite query and regression tests without changing the schema. |
| Legacy catalog integrity | Reject incomplete shard responses and verify all five expected demo documents after the create-only seed. Preserve query clauses, ordering, fixtures and catalog identity. Use the synthetic catalog tests. |
| V2 brand evidence | Require a newly introduced brand value to occur in the copied evidence using the existing label check. Retain previously validated alternatives within the same history and require new evidence after a reset. This can reject inflected brand names that the existing label contract cannot recognize. Use positive, negative, retained-state and reset tests without changing prompts or approved fixtures. |
| V2 evaluator | Count missing expected fields for a recognized wrong intent in revision 2. Preserve saved evidence and reject incompatible partial resumes. |
| ChatGPT authentication | Separate protocol types and constants, reject ambiguous callbacks and corrupt sessions, preserve public contracts, provider mechanisms, locking, ACLs, DPAPI, rotation and the persisted format. Verify with synthetic tests. Roll back the adapter and its imports together without a session migration. |
| Independent review | Submit the full change including untracked files for a separate read-only review before developer sign-off. |
| CI governance | Add the specifically approved `.github/workflows/validate.yml` file for .NET 10 restore, build, tests and diff checks. No remote branch or deployment change is authorized. |

## 3. Project coverage

| Project | Baseline C# | Current C# | Affected current files | Areas reviewed |
| --- | ---: | ---: | ---: | --- |
| AICore.Domain | 2 | 2 | 0 | Catalog and product models |
| AICore.BusinessLogic | 8 | 8 | 1 | Search rules and catalog ports |
| AICore.Modules | 20 | 20 | 3 | Orchestration, prompts and validated search criteria |
| AICore.Configurations | 15 | 15 | 2 | JSON loading, local paths and permissions |
| AICore.Contracts | 18 | 18 | 0 | Chat, catalog and session wire models |
| AICore.Localization | 3 | 3 | 0 | Message keys and culture selection |
| AICore.Sessions | 12 | 12 | 1 | SQLite lifecycle, ledgers, reservations and recovery |
| AICore.Elasticsearch | 9 | 9 | 3 | Index selection, seed and search transport |
| AICore.LLMClients | 26 | 32 | 23 | Factory, HTTP, SSE, OAuth and secure storage |
| AICore.API | 19 | 20 | 5 | Startup, authorization, hub and REST controllers |
| AICore.Console | 13 | 13 | 5 | Interactive flow, client keys and loopback transport |
| AICore.Benchmark | 47 | 47 | 8 | Profiles, admission, measurement, scoring and artifacts |
| AICore.MCP | 5 | 5 | 2 | Tool schemas, input validation and execution gates |
| AICore.Tests | 23 | 26 | 18 | Fixtures, integration hosts and regressions |

The full inventory includes 230 current C# files across 85 source directories, all 14 project files, 30 project references, central build and package settings, the solution, runtime configuration, resources, relevant documentation and fixtures. Section 10 lists the source files.

## 4. Findings and fixes

| ID | Severity | Owning files and root cause | Fix and evidence |
| --- | --- | --- | --- |
| F-01 | Medium | `OllamaClient.cs` threw raw HTTP exceptions and accepted duplicate JSON properties or an explicitly non-assistant message. CLIENT-001, CLIENT-007, SEC-006. | Shared typed HTTP classification with OpenAI and rejected the ambiguous response shapes. The 13 focused provider tests passed, including nine new cases. |
| F-02 | Low | `LLMClientFactory.cs` owned a created HTTP client until the adapter took ownership, but leaked it when adapter construction failed. ASYNC-006, CLIENT-005. | Dispose the client on failure without altering successful factory resolution. Focused provider build and tests passed. |
| F-03 | Medium | `ChatGptSessionStore.cs` checked the directory before Windows creation and unconditionally deleted a temporary file on failed creation. SEC-003, ASYNC-006. | Verify permissions after directory creation on both platforms and clean up only a temporary file created by this operation. Provider build passed. Real OAuth requires authorized external validation. |
| F-04 | High | `SqliteSessionStore.CountedTokens` could count less than a known input/output quantity when one count was missing. The admission query and displayed remaining budget used the same underestimated value. ARCH-002, NULL-003. | Approved SQL-only lower-bound correction, with compatibility tests using persisted rows. All 52 focused session, persistence, migration and finalization tests passed, including six new cases. |
| F-05 | High | `ClothingProductSearch.SearchAsync` lacked the explicit complete-shard check for Legacy queries. ELASTIC-001, SEARCH-008. | Approved shared response check, which also retains the existing Advanced check. The focused catalog suite passed all 41 cases, including partial and complete responses. |
| F-06 | High | `SeedGenerator.SeedLegacyAsync` treated a duplicate create as acceptable and verified only a total count after writing. A concurrent conflicting demo document could therefore pass startup. ELASTIC-001, ELASTIC-002. | Approved exact readback of all five demo records after visibility. The 41 focused catalog tests passed, including equal and differing concurrent documents. |
| F-07 | High | `ClothingSearchPlugin.SearchAdvancedAsync` accepted invented brand values as long as the model quoted unrelated current user text. SEC-006, AI-001, SEARCH-008. | Approved validation for newly introduced brand values, preserving prior validated alternatives and reset behavior. The 49 focused catalog, session and benchmark tests passed. |
| F-08 | High | `BenchmarkResultStore` created new Unix leases, journals and publication files with the process default creation mode. A permissive umask could violate the owner-only file contract and prevent the store from reading its own data. SEC-001, BENCH-004. | Set explicit private creation modes and preserve temporary-file ownership. Added a private-artifact lifecycle test and corrected the historical-journal test fixture to create a private file. |
| F-09 | Medium | `BenchmarkRunner.MeasureAsync` recorded a lost invocation response as a confirmed failed attempt. BENCH-003. | Record the dispatch as uncertain using the existing outcome and journal contract. Added a synthetic SignalR transport failure and comparison test. Historical scores and outcomes are preserved. |
| F-10 | Medium | `AdvancedClothingEvaluator.Evaluate` omitted required, preferred, excluded and numeric samples when a recognized non-search reply replaced a search. BENCH-002, BENCH-003. | Revision 2 counts applicable missing fields as failures and records differences. Old complete journals retain their recorded evaluator and scores. Regression checks cover recognition, missing fields, recovered reports and incompatible comparisons. |
| F-11 | High | `ChatGptLoopback.ParseCallback` accepted repeated fields as combined values and admitted an ambiguous success/error callback. SEC-003, SEC-007, TYPE-004. | Validate the single Host header, state and query cardinality. Accept one nonblank authorization code or error. Synthetic callbacks exercise rejection and successful retry. |
| F-12 | High | `ChatGptSessionStore.ReadAsync` could treat missing credential fields and an invalid scope as an active session. SEC-003, SEC-004, NULL-003. | Validate stored credentials, identity and plan permission, reject duplicate and unknown JSON members, and return a sanitized error. Retain the previous session layout and protect the file with the same platform mechanisms. |
| F-13 | Medium | `LocalDataAccess` checked ancestors during root setup only. A changed parent could redirect a later session operation. SEC-003, SEC-007. | Reuse ancestor checks on directory validation, including before session creation. Verify the temporary file before publication. Test the previous format, permissions, lock cancellation and rejected ancestors. |
| F-14 | Medium | Discovery and token readers allowed conflicting JSON members. OAuth parameters and limits were distributed across the flow and form models. CLIENT-002, SEC-004, TYPE-002 through TYPE-006. | Centralize the protocol values, separate the wire models and reject ambiguous success payloads. Validate form values, endpoint rejection, rotation, cancellation and revocation with a local synthetic transport. |
| F-15 | Medium | An interrupted old evaluator journal with every sequence present could still end in a started attempt. BENCH-002, BENCH-003. | Require a terminal outcome for every previous-revision checkpoint before recovery. Reject missing and unfinished attempts before altering the journal or reports. |
| F-16 | Medium | Two MCP integration tests exceeded their deadlines during concurrent execution with other test classes. TEST-001, ASYNC-004. | Isolate the stdio process tests from parallel class execution. Retain the original timeouts and assertions. |

## 5. Pull request and remote state

The review used the local checkout of `BugFactoryX/AICore`. GitHub returned zero open and zero closed PRs, including merged PRs. The remote advertised only main and no PR heads. The commit history showed one upstream change, 9d05f23, which improved README accessibility and related-project navigation. There was no PR or merge conflict to resolve.

An approved fast-forward of main from c7b5f46 to 9d05f23 integrated the remote README. The local CI paragraph was saved separately, reapplied and checked against the new base. All 70 other affected paths matched their pre-update state byte for byte. The index was empty and main matched origin/main after the update.

## 6. Structure and compatibility

The solution, project boundaries and public entry points remain in their original layers. These are the affected paths relative to their owning project. Each moved implementation keeps its existing runtime responsibility.

| Project | Previous location | Current location and responsibility |
| --- | --- | --- |
| LLMClients | `Clients/OpenAI/ChatGptLoopback.cs`, `ChatGptSessionStore.cs` | `Clients/OpenAI/Authentication/` owns loopback validation, exclusive access, private storage and atomic replacement. |
| LLMClients | `Clients/OpenAI/Models/ChatGptOAuthModels.cs` | `Authentication/Models/` contains `ChatGptDiscoveryDocument`, `ChatGptTokenResponse` and `ChatGptAuthorizationCallbackResult` in individual files. |
| LLMClients | `Clients/OpenAI/Models/ChatGpt{AuthorizationCodeRequest,RefreshTokenRequest,RevocationRequest,Session}.cs` | The four types move to `Clients/OpenAI/Authentication/Models/`. `ChatGptOAuthProtocol` owns the provider parameters, values and scope check. |
| LLMClients | `Clients/OpenAI/Mappers/ChatGptMapper.cs` | `Clients/OpenAI/Authentication/Mappers/ChatGptAccountMapper.cs` projects registration and credential state. |
| LLMClients | `Clients/OpenAI/Models/OpenAiResponseModels.cs` | `Models/ChatGptModelCatalog.cs` owns catalog DTOs. The response stream retains its own models. Both providers use `Clients/LlmHttpErrorClassifier.cs` and `Clients/LlmWireValues.cs`. |
| API | `DependencyInjection/SessionAccessRegistration.cs`, filter embedded in `Controllers/SessionsController.cs` | `Sessions/SessionAccessRegistration.cs` and `Sessions/SessionExceptionFilterAttribute.cs` group local account access and error translation. |
| Console | `Clients/ChatHubClient.cs`, `Clients/InteractiveSessionKey.cs`, `Clients/SessionApiClient.cs` | `Chat/ChatHubClient.cs` and `Sessions/{InteractiveSessionKey,SessionApiClient}.cs` group transport by consumer. The common loopback handler stays in `Clients/`. |
| Tests | `Sessions/ConsoleSessionTests.cs`, `ConsoleTestTerminal.cs`, `ConsoleSessionFixture.cs`, `ProviderUsageTests.cs` | `ConsoleClient/` owns the console tests and terminal. `Sessions/LocalSessionApiFixture.cs` serves the shared host. `Providers/ProviderClientTests.cs` covers provider behavior alongside the two ChatGPT test classes. |

The approved authentication plan keeps the public `ChatGptAuthentication` façade in the OpenAI namespace. A single store owns serialization, DPAPI, Unix permissions, locking and replacement because these operations share a critical section. The session keeps the original property names, optional pending client ID and separate registration. A cancelled caller can observe cancellation after a successful refresh, with the rotated credential already durably saved. OAuth test access uses the existing project-level friend assembly pattern.

Fixed protocol values have an owning adapter. The internal mappers reuse common wire role names. Provider codes stay at the transport boundary and map to existing typed errors. Algorithmic indices and test wire literals remain explicit where they document the expected contract. The configuration loaders, packaging paths, approved fixtures, prompts, storage schema and public API signatures retain their existing contracts.

## 7. Governance inventory

The three research documents informed the use of scoped routing, risk-based review and executable validation. The active instruction chain has a 6,139-byte root and two scoped files of 833 and 614 bytes. There are no tracked override files, ADRs or repository hooks. The root and each nested file apply together for the corresponding feature.

| Rule and canonical source | Scope, authority and severity | Enforcement | Duplication, conflict and action |
| --- | --- | --- | --- |
| [Root instructions](../AGENTS.md) | Entire checkout, HARD and STOP_REQUIRED, blocking | Scope review, Git state and explicit permission | Claude and Copilot route to one source. KEEP precedence, add executable commands and completion criteria. |
| [GOV-001 through GOV-009](engineering-guidelines.md#development-governance) | All work, mandatory, STRICT for security and contract changes | Human approval, review and recorded checks | KEEP one workflow definition. Link authority, workflow and enforcement. |
| [ARCH, STRUCT, REF](engineering-guidelines.md#architecture-and-dependency-injection) | Project and feature ownership, mandatory | Project references, compile, source and namespace checks | KEEP the project map in architecture. Update physical paths where affected. |
| [METHOD, TYPE, COLL, USING, ASYNC](engineering-guidelines.md#c-coding-standards) | All C# projects, mandatory | Compiler, analyzers, formatter, focused tests and review | KEEP per-project imports and typed contracts. Consolidate repeated wire values in the owning adapter. |
| [CONFIG and SEC](engineering-guidelines.md#configuration-hard-rules) | Configuration, secrets and authentication, blocking | Exact path approval, option validation, private storage, scoped session authorization | KEEP source and packaging ownership. The only approved new configuration file is the workflow. |
| [DB-001 and DB-002](engineering-guidelines.md#protected-data-access) | Protected DataAccess and stored procedures, blocking | Path inspection and developer approval | KEEP. No protected files or schema changes in this diff. |
| [Module instructions](../Application/AICore.Modules/AGENTS.md) and [SEARCH-008](engineering-guidelines.md#search-008-change-control) | Search semantics, blocking | Specific approvals, synthetic transport and state tests | KEEP local tracing requirements. Apply the approved shard, seed and brand checks only. |
| [Benchmark instructions](../Tools/AICore.Benchmark/AGENTS.md) and [BENCH, MCP](engineering-guidelines.md#mcp-and-benchmark) | Measurement, run ownership and live execution, blocking for external effects | Profile limits, lease, journal, evaluator revision and request approval | KEEP shared CLI and MCP service. Clarify recovery and evidence compatibility. |
| [Verification](engineering-guidelines.md#verification-and-review) and [.editorconfig](../.editorconfig) | Build, testing and review, mandatory checks and editor preferences | Local commands and approved [CI](../.github/workflows/validate.yml) | TECHNICALLY_ENFORCE restore, Release build, tests and committed diff. Branch protection and additional enforcement need a separate decision. |

The root instruction file and detailed guide link to the same canonical rule definitions. Platform instructions stay short. README, getting started, architecture, configuration, API, provider, module and benchmark documents describe the actual runtime paths. The two bundled system prompts remain application inputs. The guide now distinguishes the conditional Semantic Kernel integration from the current typed extraction path.

The review applied GOV-005, USING-005, COLL-007, TYPE-008, METHOD-009, METHOD-010, STRUCT-008 and REF-006. The collection checks covered unique query fields, catalog identity, shard completeness, persisted token lower bounds, condition kinds and benchmark checkpoint order. Session and benchmark writes retain exclusive ownership, cancellation boundaries and explicit cleanup. The OAuth test fixture uses isolated credentials and a private directory. No real account data entered the review.

## 8. Verification and independent review

The initial SDK 11 build and 121-test baseline preceded the changes. The Microsoft .NET 10.0.402 Windows SDK was downloaded to an isolated directory and its SHA-512 checksum matched the official release manifest. Restore used the repository's existing package mappings. A separate local SDK 10.0.405 container used a read-only source copy and the 74 packages referenced by the solution. The Linux harness mapped the original package source name to a local cache inside the isolated copy. The first attempt with a direct source override failed at NuGet mapping before compilation.

The first focused run had one failure. A targeted follow-up passed all 23 selected tests. A subsequent Windows Release run passed 165 of 167 tests. Two MCP tests timed out during discovery and resumption. All four tests in `BenchmarkMcpTests` and the separate stateful MCP test now run outside parallel class execution. Their original deadlines and assertions remain in place. Windows scheduling and external host load affect these tests. The final results below refer to the corrected source.

The independent reviewer inspected the complete refactoring, including untracked files. Two findings were confirmed and corrected. The old evaluator recovery now checks terminal outcomes and the ID-token validator uses the named 30-second clock skew. The reviewer rechecked both corrections in source and reviewed the signed identity cases, timing fixes, formatting and report. The focused review found no further regression. Twenty files received whitespace-only adjustments, checked against the pre-format source. The formatter did not change line-ending conventions.

The API integration test uses packaged settings and real registration with an isolated data root and disabled Elasticsearch. It starts Kestrel on loopback and checks health and active modules. The other integration paths exercise SQLite, session keys, REST, SignalR, Console recovery and MCP stdio. The OAuth tests use a local browser callback, synthetic signed identity and simulated provider transport. The catalog tests use synthetic Elasticsearch transport and existing expectations. The session accounting tests reopen persisted rows. V2 evaluator tests cover all three historical journal cases.

Source verification included public signatures, 30 project references, namespace and import alignment, prompt and fixture packaging, all 444 local Markdown links and anchors, protected paths, local diff whitespace and untracked files. Generated build products, third-party packages, user credentials and external data are EXCLUDED_WITH_REASON because they fall outside source ownership. The release artifact checks use the project build's existing MCP publish target. The build outputs are generated through normal build commands.


| Check | Result |
| --- | --- |
| Windows SDK 10.0.402 restore and Release build | Passed on all 14 projects, zero warnings and zero errors. |
| Windows Release tests | 169 passed, zero failed, zero skipped. Both isolated MCP cases passed. |
| Windows Debug build and tests | Passed on all 14 projects, zero warnings and zero errors. All 169 tests passed, zero skipped. |
| Linux SDK 10.0.405 Release build and tests | Offline restore passed. Build passed with zero warnings and zero errors. All 169 tests passed, zero skipped. The SDK reported a workload verification notice during offline setup. |
| Static analysis | Compiler and SDK analyzers reported no Release warnings. The final solution-wide `dotnet format --verify-no-changes --no-restore` passed. |
| Structure and Git | No missing project references, outward dependency violations, stale moved types or namespace mismatches. The index was empty. `git diff --check` and separate checks for all 28 new paths passed. |


The final validation ran `dotnet restore AICore.sln`, `dotnet build AICore.sln -c Release --no-restore`, `dotnet test AICore.sln -c Release --no-build --no-restore` and the corresponding Windows Debug commands. The Windows formatter used `dotnet format AICore.sln --verify-no-changes --no-restore`. Each platform used the same application code and fixtures. The Linux tests used the private Unix file mode checks. The Windows tests exercised DPAPI and ACL validation.

## 9. Remaining evidence and decisions

**PARTIALLY_COMPLETED** pending developer sign-off and external verification. The local refactoring is ready for developer review under GOV-007. The working tree includes the approved workflow and this audit. The index is empty. The only history change is the authorized fast-forward.

- **STOP_REQUIRED · MCP-004, TEST-003 and ELASTIC-001.** A live benchmark or catalog seed would require an approved instance, profile, execution budget and operator credentials. The configured API was unavailable at the initial loopback probe. Read-only MCP discovery returned four profiles and the V2 brand-exclusion case. The live model, catalog, and real ChatGPT sign-in remain unverified. A separate approval of the target and budget would allow a controlled run. Existing tests provide deterministic backend evidence.
- **SEARCH-008.** The current evidence check can reject inflected brands. The compatibility path accepts brands from saved history, including values created before this validation existed. Other free-form model fields still depend on the approved interpretation contract. Revalidating historical criteria or changing language handling requires a specific search decision.
- **SEC-003.** File locks serialize cooperating processes. Path and permission checks reduce link and replacement risks, while the filesystem still has a check-to-use interval. Unix storage relies on owner-only permissions. Windows uses DPAPI and ACLs. A provider response lost after remote rotation can require new sign-in.
- **GOV-004 and CONFIG-001.** The workflow was reviewed locally. Remote runner results and branch protection are outside the local evidence. Further policy automation requires a separate decision. No deployment, push or new pull request was requested.
- **Performance.** The transport and recovery paths avoid an extra request for a freshly rotated token or a completed historical run. Validation adds a readback after Legacy seed and path checks on local data. The review establishes call counts and correctness using fixtures. Live model latency, cost and throughput remain unmeasured.


## 10. File-by-file coverage

Each row lists the reviewed C# sources in one directory. Names omit the `.cs` extension. **Bold** denotes an added, moved, fixed or refactored file. *Italic* marks a formatting-only change. The remaining files were reviewed and required no change. Section 6 records the old paths. The project table counts each current file once.

### AICore.BusinessLogic

| Directory within project | C# files |
| --- | --- |
| `Features/ClothingSearch/Catalog` | ClothingCatalog, ClothingFacet, ClothingFields, ClothingProduct, ClothingProductFamily, *ClothingSearchCriteria*, IClothingProductSearch |
| `.` | GlobalUsings |

### AICore.Modules

| Directory within project | C# files |
| --- | --- |
| `Abstractions` | IChatModule, ILLMClient |
| `Configurations` | ActiveModuleOptions, ActiveModulesConfigurationException, ActiveModulesOptions |
| `.` | GlobalUsings |
| `Models` | LlmClientException, LlmRequestDto, LlmResponseDto, SessionTurnContext |
| `Modules/ClothingSearch` | *ClothingSearchModule*, ClothingSearchResult |
| `Modules/ClothingSearch/Extraction` | ClothingExtraction, ClothingIntent, ClothingIntentResult, ClothingRequestedCondition, ClothingSearchIntentResult |
| `Modules/ClothingSearch/Plugins` | **ClothingSearchPlugin** |
| `Orchestration` | LlmCallExecutor, *PromptOrchestrator* |

### AICore.Configurations

| Directory within project | C# files |
| --- | --- |
| `.` | ApiOptions, AppSettings, CatalogSeedProfile, ElasticsearchIndicesOptions, ElasticsearchOptions, GlobalUsings, **LocalDataAccess**, LocalDataOptions, **LocalDataPaths**, LocalSessionKey, LocalizationOptions, SessionBudgetOptions, SessionModelOptions, SessionTariffOptions, SessionsOptions |

### AICore.Contracts

| Directory within project | C# files |
| --- | --- |
| `.` | ApiEndpoints, GlobalUsings |
| `Models` | ActiveModuleDto, ChatErrorCode, ChatRequestDto, ChatResponseDto, ChatRuntimeRevisionDto, ClothingCatalogRevisionDto |
| `Models/Clothing` | ClothingSearchDto |
| `Models/Extraction` | ExtractionConditionDto, ExtractionConditionKind, ExtractionIssueCode, ExtractionIssueDto, ExtractionResponseDto |
| `Models/Sessions` | ChatTurnDto, HistoryDto, SessionDto, SessionUsageDto |

### AICore.Localization

| Directory within project | C# files |
| --- | --- |
| `Constants` | LocalizationKeys |
| `.` | GlobalUsings |
| `Resources` | Messages |

### AICore.Sessions

| Directory within project | C# files |
| --- | --- |
| `Abstractions` | ISessionStore |
| `DependencyInjection` | SessionRegistration |
| `Exceptions` | SessionException |
| `.` | GlobalUsings |
| `Models` | ChatTurn, History, Session |
| `Persistence/Sqlite` | SessionDatabase, **SqliteSessionStore** |
| `Services` | SessionService |
| `Usage` | ModelCall, SessionTariff |

### AICore.Domain

| Directory within project | C# files |
| --- | --- |
| `.` | GlobalUsings |
| `Models` | ChatPrompt |

### AICore.Elasticsearch

| Directory within project | C# files |
| --- | --- |
| `ClothingSearch` | *AdvancedClothingQuery*, **ClothingProductSearch** |
| `.` | ElasticsearchResponses, GlobalUsings |
| `SeedGenerators` | AdvancedClothingSeed, ClothingIndexMapping, ISeedGenerator, SeedDataHostedService, **SeedGenerator** |

### AICore.LLMClients

| Directory within project | C# files |
| --- | --- |
| `Clients` | **LLMClientFactory**, **LlmHttpErrorClassifier**, **LlmWireValues** |
| `Clients/Ollama/Mappers` | **OllamaMapper** |
| `Clients/Ollama/Models` | OllamaChatRequest, OllamaChatResponse |
| `Clients/Ollama` | **OllamaClient** |
| `Clients/OpenAI/Authentication` | **ChatGptLoopback**, **ChatGptOAuthProtocol**, **ChatGptSessionStore** |
| `Clients/OpenAI/Authentication/Mappers` | **ChatGptAccountMapper** |
| `Clients/OpenAI/Authentication/Models` | **ChatGptAuthorizationCallbackResult**, **ChatGptAuthorizationCodeRequest**, **ChatGptDiscoveryDocument**, **ChatGptRefreshTokenRequest**, **ChatGptRevocationRequest**, **ChatGptSession**, **ChatGptTokenResponse** |
| `Clients/OpenAI` | **ChatGptAuthentication**, ChatGptAuthenticationException, **OpenAiClient** |
| `Clients/OpenAI/Mappers` | **OpenAiMapper** |
| `Clients/OpenAI/Models` | ChatGptAccountDto, ChatGptAuthenticationError, **ChatGptModelCatalog**, ChatGptModelDto, ChatGptSignOutDto, OpenAiChatRequest, **OpenAiResponseModels** |
| `Configurations` | LlmConnectionOptions, **LlmConnectionValidation** |
| `.` | **GlobalUsings** |

### AICore.API

| Directory within project | C# files |
| --- | --- |
| `Commands` | ApiCommand, ApiCommandKind |
| `Commands/ChatGpt` | *ChatGptCommands* |
| `Controllers` | HealthController, ModulesController, **SessionsController** |
| `DependencyInjection` | *ElasticsearchRegistration*, LlmClientRegistration, ServiceRegistration |
| `.` | GlobalUsings, Program |
| `Hubs` | ChatHub |
| `Sessions` | LocalSessionHost, **SessionAccessRegistration**, SessionAuthenticationHandler, **SessionExceptionFilterAttribute** |
| `Startup` | ApiLogging, ApiStartup, ChatConfiguration, SentryExportOptions |

### AICore.Tests

| Directory within project | C# files |
| --- | --- |
| `Benchmark` | **BenchmarkFixtureTests**, **BenchmarkMcpTests**, **LegacyBenchmarkTests**, **StatefulBenchmarkTests** |
| `Catalog` | **AdvancedClothingQueryTests**, AdvancedClothingSeedTests, **ClothingSearchExamplesTests**, **ClothingSeedTransportTests**, **StatefulClothingSearchTests**, **SyntheticClothingIndex** |
| `ConsoleClient` | **ConsoleSessionTests**, **ConsoleTestTerminal** |
| `.` | **GlobalUsings** |
| `Providers` | **ChatGptAuthenticationTests**, **ChatGptSessionStoreTests**, **ProviderClientTests** |
| `Sessions` | ClothingSessionTests, **LocalSessionApiFixture**, PrivateSessionTestData, **SessionApiTests**, SessionFinalizationTests, SessionMigrationTests, **SessionPersistenceTests**, StatefulChatTests, StatefulSignalRTests, SyntheticChat |

### AICore.Benchmark

| Directory within project | C# files |
| --- | --- |
| `.` | *BenchmarkCommands*, GlobalUsings, Program |
| `Benchmarks` | *BenchmarkScenarioLoader* |
| `Benchmarks/Datasets` | BenchmarkCase, BenchmarkDataset |
| `Benchmarks/Profiles` | BenchmarkOptions |
| `Clients` | BenchmarkApiClient |
| `Contracts/DTOs` | BenchmarkDialogueTurnDto, BenchmarkTestCaseDto |
| `Contracts/DTOs/Execution` | BenchmarkCountsDto, BenchmarkRunRequestDto, BenchmarkRunStatusDto |
| `Contracts/DTOs/Extraction` | BenchmarkExtractionExpectationDto, BenchmarkExtractionMetricsDto, BenchmarkExtractionResultDto, BenchmarkFieldComparisonDto, BenchmarkFieldMetricsDto |
| `Contracts/DTOs/Results` | BenchmarkComparisonDto, BenchmarkDialogueMetricsDto, BenchmarkFailedCaseDto, BenchmarkFailedCasesDto, BenchmarkMetricsDto, BenchmarkResultDto, BenchmarkTurnResultDto |
| `Contracts/Enums` | BenchmarkError, BenchmarkRunState |
| `Contracts/Exceptions` | BenchmarkRunException |
| `DependencyInjection` | BenchmarkRegistration |
| `Execution` | BenchmarkLimits, **BenchmarkRunService**, **BenchmarkRunner** |
| `Execution/Evaluation` | **AdvancedClothingEvaluator**, ClothingSearchEvaluator, IBenchmarkEvaluator, StructuredExtractionEvaluator |
| `Execution/Models` | BenchmarkCaseWork, BenchmarkOutcome, BenchmarkScenario, BenchmarkScore |
| `Results` | *BenchmarkReport*, **BenchmarkResultStore** |
| `Results/Mappers` | *BenchmarkMapper* |
| `Results/Models` | BenchmarkCaseCheckpoint, BenchmarkComparability, BenchmarkComparisonCondition, BenchmarkRunSnapshot |

### AICore.Console

| Directory within project | C# files |
| --- | --- |
| `Chat` | **ChatHubClient**, ChatMetrics, ChatPage, ChatScreen, ChatSession |
| `Clients` | **LoopbackTransportHandler**, ModulesApiClient |
| `DependencyInjection` | ServiceRegistration |
| `.` | **GlobalUsings**, Program |
| `Menus` | MainMenu |
| `Sessions` | **InteractiveSessionKey**, **SessionApiClient** |

### AICore.MCP

| Directory within project | C# files |
| --- | --- |
| `Contracts` | BenchmarkProfileDto, BenchmarkProfilesDto |
| `.` | GlobalUsings, *Program* |
| `Tools` | *BenchmarkTools* |
