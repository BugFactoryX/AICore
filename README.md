# AICore – Modular AI Orchestration Platform

## Project Overview

AICore is a .NET platform for building and evaluating AI workflows. Its 12-project Clean Architecture separates task-specific modules from model providers, search adapters, and client tools. The included Clothing Search module turns natural-language requests into validated product queries.

[Ollama Quick Start](#quick-start) · [OpenAI – ChatGPT OAuth Quick Start](#chatgpt-oauth-quick-start)

## Technology Stack & Badges

![.NET 10](https://img.shields.io/badge/.NET-10-512BD4?style=flat-square)
![C#](https://img.shields.io/badge/C%23-512BD4?style=flat-square)
![ASP.NET Core](https://img.shields.io/badge/ASP.NET%20Core-1D4ED8?style=flat-square)
![SignalR](https://img.shields.io/badge/SignalR-1D4ED8?style=flat-square)
![Clean Architecture](https://img.shields.io/badge/Clean%20Architecture-1D4ED8?style=flat-square)

The stack includes .NET 10 and C#, ASP.NET Core with OpenAPI and SignalR, Spectre.Console, the Elasticsearch .NET client, and the .NET Model Context Protocol (MCP) SDK.

## Key Features

- **Provider-independent orchestration.** Configuration selects a registered module and a model connection. Modules use the same LLM interface with Ollama or OpenAI.
- **Structured entity extraction.** Clothing Search validates required conditions, preferences, and exclusions against catalog data before querying Elasticsearch.
- **Benchmarks through the application.** The CLI and MCP server share one benchmark engine for testing chat and extraction through the public API.
- **Localized UI.** The Console and selected API messages use English, Hungarian, and Russian RESX resources.

## System Architecture

The ASP.NET Core API is the composition root. Modules own prompt orchestration. BusinessLogic owns deterministic catalog rules and the search contract. Infrastructure owns the LLM factory and external adapters. The diagram shows runtime calls. [Project dependencies](docs/architecture.md#project-dependencies)

```mermaid
flowchart LR
    Console["AICore.Console"] -->|REST and SignalR| API["AICore.API"]
    Agent["MCP client"] -->|stdio| MCP["AICore.MCP"]
    MCP --> Benchmark["AICore.Benchmark"]
    Benchmark -->|REST and SignalR| API
    API --> Modules["AICore.Modules"]
    Modules --> Business["AICore.BusinessLogic"]
    Modules -->|ILLMClient| LLM["AICore.LLMClients"]
    Modules -->|Catalog search port| Search["AICore.Elasticsearch"]
    LLM --> Provider["Ollama or OpenAI"]
    Search --> Catalog["Elasticsearch catalog"]
```

## AI Execution Flow

1. Clients discover active modules and their models with `GET /api/modules/active`. They invoke `Chat` at `/hubs/chat` with a prompt and specify the module ID when multiple modules are active.
2. The hub calls `PromptOrchestrator` in `AICore.Modules`. The orchestrator constructs a domain `ChatPrompt` and directly invokes one of the modules bound to its LLM client during API startup.
3. Clothing Search obtains the intent and conditions in one model call. For product searches, its plugin uses the BusinessLogic catalog rules and performs the Elasticsearch lookup through the catalog port.
4. The hub returns one typed response with a correlation ID. Chat can return a conversation reply, a localized clarification, or formatted catalog hits. `/extract <request>` returns a versioned JSON result in the same response, with conditions, validation issues, and matched product IDs.

[API reference](docs/api-reference.md) · [Chat execution](docs/ai/orchestration.md) · [Clothing Search](docs/ai/modules.md#clothing-search)

## LLM Providers & Authentication

| Provider | API | Authentication |
| --- | --- | --- |
| Ollama | Native `POST /api/chat` | Unauthenticated local access or an API key |
| OpenAI | Responses API | API key or browser-based ChatGPT OAuth for eligible accounts |

Each connection selects one model. For API-key mode, set `UseChatGPT` to `false` and supply `LLMConnections__<ConnectionId>__ApiKey` to the API process from a local secret store. Keep `ApiKey` empty in tracked JSON. See the [provider guide](docs/ai/llm-providers.md) for authentication modes.

<a name="chatgpt-oauth-quick-start"></a>

## OpenAI – ChatGPT OAuth Quick Start

Use your ChatGPT account without an API key. Open PowerShell in the checkout directory that contains `AICore.sln`. You need the .NET 10 SDK, an eligible ChatGPT account, and a local Elasticsearch instance at `http://localhost:9200` without authentication for the Clothing Search demo.

1. In [`Common/AICore.Configurations/Configurations/llm-connections.json`](Common/AICore.Configurations/Configurations/llm-connections.json), replace the existing entry with `"Id": "OpenAI"` using the OpenAI object below. Keep any other entries in `LLMConnections`. The active module selects the connection it uses.

   ```json
   {
     "LLMConnections": [
       {
         "Id": "OpenAI",
         "Provider": "OpenAI",
         "Endpoint": "https://api.openai.com/v1/",
         "ModelId": "gpt-6.2-sol",
         "ApiKey": "",
         "UseChatGPT": true,
         "TimeoutSeconds": 300
       }
     ]
   }
   ```

   `ModelId` is the model to request. `UseChatGPT` enables browser-based OAuth. Leave `ApiKey` empty and make sure `LLMConnections__OpenAI__ApiKey` is unset in the environment used to run the API. `TimeoutSeconds` limits the model call, including reading the response.

2. Set [`Common/AICore.Configurations/Configurations/active-modules.json`](Common/AICore.Configurations/Configurations/active-modules.json) as shown. `ConnectionId` selects the LLM connection used by the active `ClothingSearch` module.

   ```json
   {
     "ActiveModules": {
       "Chat": [
         {
           "Id": "ClothingSearch",
           "ConnectionId": "OpenAI"
         }
       ]
     }
   }
   ```

3. Stop any running API with Ctrl+C before running these commands. On Windows, the running process can lock DLLs that `dotnet run` needs to rebuild. Run sign-in and the API as the same OS user. Sign in through the browser that opens and allow ChatGPT plan access. AICore stores the session locally for that OS user and reuses it on subsequent starts while it remains valid. If you already have a valid session, proceed to model discovery.

   ```powershell
   dotnet run --project ".\Presentation\AICore.API\AICore.API.csproj" -- --chatgpt-login
   ```

4. List the models available to that ChatGPT account. Set `ModelId` to an ID from the command output. `gpt-6.2-sol` is an example. The command is the source for your account's current list. Use a test chat to verify generation with the chosen model. [Model discovery](docs/ai/llm-providers.md#model-discovery)

   ```powershell
   dotnet run --project ".\Presentation\AICore.API\AICore.API.csproj" -- --chatgpt-models
   ```

5. Rebuild the solution to copy the settings to the Release output. For a fresh local catalog, run the import command with Elasticsearch running.

   ```powershell
   dotnet build .\AICore.sln -c Release
   dotnet ".\Presentation\AICore.API\bin\Release\net10.0\AICore.API.dll" --import-clothing-catalog ".\Common\AICore.Configurations\Data\clothing-products.json"
   ```

6. Start the API and Console from the solution root in separate PowerShell terminals.

   ```powershell
   # API
   dotnet run --project ".\Presentation\AICore.API\AICore.API.csproj" -c Release --no-build

   # Console
   dotnet run --project ".\Tools\AICore.Console\AICore.Console.csproj" -c Release --no-build
   ```

   Confirm that the Console shows **Provider** `OpenAI` and **Model** set to your selected ID. Select **Chat** (**Beszélgetés** in Hungarian) and send the following prompt. With the imported sample catalog, the expected match is `DEMO-01`.

   ```text
   Fekete férfi Nike pólót keresek XL méretben.
   ```

See the [OAuth session and model guide](docs/ai/llm-providers.md#chatgpt-oauth) for consent, sign-out, and account limits.

## Elasticsearch Integration

Clothing Search uses Elasticsearch for catalog field values and product lookup. It supports exact filters and exclusions for product type, brand, audience, color, and size, with ranking based on optional preferences.

Load the JSON catalog explicitly with the import command in [Quick Start](#quick-start). The import creates the configured index if needed, verifies its mapping, and creates missing documents by product ID. Normal API startup leaves the catalog untouched. The default index remains `iacore-clothing-products-v1` for compatibility. [Catalog import](docs/getting-started.md#import-the-clothing-catalog)

## Benchmark & MCP

The benchmark engine runs versioned fixtures through the public API, using REST for metadata and SignalR for chat. `clothing-smoke` checks product IDs from the versioned `/extract` result. `clothing-extraction` scores the structured response at field level and scores product matches separately. Runs record end-to-end latency, throughput, outcomes, and evaluation coverage. Results are saved as JSON and Markdown.

After the Release build, list CLI profiles and publish the local stdio server for the project's `aicore_benchmark` Codex registration. In a trusted Codex session, call `list_benchmarks` to confirm discovery. [Benchmark guide](docs/benchmarking.md) · [Codex project configuration](.codex/config.toml)

```sh
dotnet run --project Tools/AICore.Benchmark -c Release --no-build -- list
dotnet publish Tools/AICore.MCP -c Release -o .artifacts/AICore.MCP
```

| MCP tool | Purpose |
| --- | --- |
| `list_benchmarks` | List benchmark profiles and execution limits. |
| `start_benchmark` | Start a benchmark and return its run ID. |
| `get_benchmark_status` | Read run state and outcome counts. |
| `get_benchmark_results` | Read metrics and results, including partial results. |
| `cancel_benchmark` | Request cancellation of a run owned by the current server. |
| `resume_benchmark` | Resume an eligible run or regenerate its reports. |
| `get_test_case` | Inspect an approved fixture and its expected result. |
| `get_failed_cases` | Inspect failed or unscored attempts and field metrics. |
| `compare_benchmarks` | Compare saved runs and report limits on comparability. |

Starting or resuming a benchmark requires approval and may send fixture prompts to the configured external provider and incur costs.

### Benchmark-driven prompt optimization

```mermaid
flowchart LR
    Profile["Choose a profile"] --> Baseline["Run an approved baseline"]
    Baseline --> Failures["Inspect failed cases and field differences"]
    Failures --> Prompt["Edit and verify the system prompt"]
    Prompt --> Candidate["Run a candidate with a new run ID"]
    Candidate --> Compare["Compare results and record the decision"]
```

Keep the profile, catalog, evaluator, application behavior, and expected results fixed. Record any measurement conditions you cannot verify. [MCP usage rules](docs/engineering-guidelines.md#mcp-usage)

## AI Engineering Governance

Engineering Governance V2 defines architectural boundaries, credential handling, and verification for AI-assisted changes. The root `AGENTS.md` is the repository-wide entry point and routes tasks to the applicable sections of the canonical Engineering Guidelines. The GitHub Copilot adapter points to the same entry point. [AGENTS.md](AGENTS.md) · [Task routing](AGENTS.md#task-routing) · [Engineering Guidelines](docs/engineering-guidelines.md) · [Copilot instructions](.github/copilot-instructions.md)

## Repository Structure

```text
Application/     AICore.BusinessLogic, AICore.Modules
Common/          AICore.Configurations, AICore.Contracts, AICore.Localization
Domain/          AICore.Domain
Infrastructure/  AICore.Elasticsearch, AICore.LLMClients
Presentation/    AICore.API
Tools/           AICore.Benchmark, AICore.Console, AICore.MCP
docs/            Architecture, setup, and engineering guides
AICore.sln       Solution entry point
```

## Quick Start

1. Install Git, the .NET 10 SDK, and Ollama. Have a local Elasticsearch instance running at `http://localhost:9200` without authentication. [Download .NET 10](https://dotnet.microsoft.com/en-us/download/dotnet/10.0) · [Download Ollama](https://ollama.com/download)
2. Clone the repository.

   ```sh
   git clone https://github.com/BugFactoryX/AICore.git
   cd AICore
   ```

3. Select `OllamaConnectionQwen3` in `ActiveModules.Chat[0].ConnectionId` for this walkthrough. With Ollama running at `http://localhost:11434`, pull the model. Start the server with `ollama serve` if needed. [Configuration files](#configuration)

   ```sh
   ollama pull qwen3:8b
   ```

4. Build and import the sample catalog from the repository root.

   ```sh
   dotnet build AICore.sln -c Release
   dotnet Presentation/AICore.API/bin/Release/net10.0/AICore.API.dll --import-clothing-catalog Common/AICore.Configurations/Data/clothing-products.json
   ```

5. Run the API and Console from the repository root in separate terminals.

   ```sh
   # API
   dotnet run --project Presentation/AICore.API -c Release --no-build

   # Console
   dotnet run --project Tools/AICore.Console -c Release --no-build
   ```

   The API listens at `http://127.0.0.1:5000` with the supplied address. In the Console, select **Chat** (**Beszélgetés** in Hungarian) and try `Fekete férfi Nike pólót keresek XL méretben.`

## Configuration

| File | Responsibility |
| --- | --- |
| [appsettings.json](Common/AICore.Configurations/Configurations/appsettings.json) | Loopback API address, culture, and local Elasticsearch settings |
| [active-modules.json](Common/AICore.Configurations/Configurations/active-modules.json) | Active chat modules and their connection IDs |
| [llm-connections.json](Common/AICore.Configurations/Configurations/llm-connections.json) | Provider, endpoint, model, authentication, and generation settings |
| [Benchmark profiles](Tools/AICore.Benchmark/Benchmarks/Profiles/) | Dataset selection, repetitions, parallelism, and time limits |

Rebuild after editing source settings so they are copied to the output. Local application data retains the legacy `IACore/ChatGPT` and `IACore/Benchmark` directories for existing sessions and benchmark results. [Configuration guide](docs/configuration.md) · [API diagnostics](docs/configuration.md#api-diagnostics)

## Documentation

- [Getting Started](docs/getting-started.md) and [Configuration](docs/configuration.md)
- [Architecture](docs/architecture.md) and [API Reference](docs/api-reference.md)
- [Prompt Orchestration](docs/ai/orchestration.md), [AI Modules](docs/ai/modules.md), and [LLM Providers](docs/ai/llm-providers.md)
- [Benchmarking and MCP](docs/benchmarking.md) and [Engineering Guidelines](docs/engineering-guidelines.md)

## Current Limitations

- The solution has no test project. Build and targeted external regression probes provide separate verification results.
- The API binds to loopback without client authentication. The repository ships Clothing Search. Chat returns a single response per invocation. [API reference](docs/api-reference.md)
- ChatGPT OAuth depends on account eligibility, model availability, and provider usage limits. [OpenAI preview limits](https://developers.openai.com/siwc/token-sharing-open-source/preview-limitations)
- Benchmarks measure the complete API path. Provider-only latency, token counts, and time to first token are unavailable. Partially recorded runs remain readable. Resuming them requires measurement conditions the API does not expose. [Metrics](docs/benchmarking.md#read-and-compare-results) · [Resume behavior](docs/benchmarking.md#storage-and-resume)
