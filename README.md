# AICore – Modular AI Orchestration Platform

## Project Overview

AICore is a .NET platform for building and evaluating AI workflows. The solution contains 14 projects, including `AICore.Tests`. Its Clean Architecture separates task-specific modules from model providers, persistence adapters, and client tools. The included Clothing Search module turns natural-language requests into validated product queries.

[Ollama Quick Start](#quick-start) · [OpenAI – ChatGPT OAuth Quick Start](#chatgpt-oauth-quick-start) · [Isolated Windows runtime and Visual Studio](docs/getting-started.md#run-with-the-isolated-windows-runtime)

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

Clients discover active modules over REST and send a prompt with SignalR. Clothing Search extracts intent in one model call, validates typed conditions against the catalog, and formats the result. The same chat invocation supports a versioned `/extract` response and authenticated conversation sessions. [Chat execution](docs/ai/orchestration.md) · [Clothing Search](docs/ai/modules.md#clothing-search) · [API reference](docs/api-reference.md)

## LLM Providers & Authentication

| Provider | API | Authentication |
| --- | --- | --- |
| Ollama | Native `POST /api/chat` | Unauthenticated local access or an API key |
| OpenAI | Responses API | API key or browser-based ChatGPT OAuth for eligible accounts |

Each connection selects one model. For API-key mode, set `UseChatGPT` to `false` and set `LLMConnections:<ConnectionId>:ApiKey` in the protected `Secrets/secrets.json` under the [local data root](docs/configuration.md#local-data-directory). The optional environment variable `LLMConnections__<ConnectionId>__ApiKey` takes precedence. Keep `ApiKey` empty in tracked JSON. See the [provider guide](docs/ai/llm-providers.md) for authentication modes.

<a name="chatgpt-oauth-quick-start"></a>

## OpenAI – ChatGPT OAuth Quick Start

Use your ChatGPT account without an API key. Open PowerShell in the checkout directory that contains `AICore.sln`. You need the .NET 10 SDK, an eligible ChatGPT account, and the [dedicated AICore Elasticsearch instance](docs/getting-started.md#prepare-the-dedicated-elasticsearch-instance) for the Clothing Search demo.

1. Add the following object to the existing `LLMConnections` array in [`llm-connections.json`](Common/AICore.Configurations/Configurations/llm-connections.json). Using `OpenAIChatGPT` as a separate connection ID lets you keep the existing OpenAI API-key connection.

   ```json
   {
     "Id": "OpenAIChatGPT",
     "Provider": "OpenAI",
     "Endpoint": "https://api.openai.com/v1/",
     "ModelId": "gpt-6.2-sol",
     "ApiKey": "",
     "UseChatGPT": true,
     "TimeoutSeconds": 300
   }
   ```

   `ModelId` is the model to request. `UseChatGPT` enables browser-based OAuth. Leave `ApiKey` empty and leave the local secret and environment override for `OpenAIChatGPT` unset. `TimeoutSeconds` limits the model call, including reading the response.

2. Set [`Common/AICore.Configurations/Configurations/active-modules.json`](Common/AICore.Configurations/Configurations/active-modules.json) as shown. `ConnectionId` selects the LLM connection used by the active `ClothingSearch` module.

   ```json
   {
     "ActiveModules": {
       "Chat": [
         {
           "Id": "ClothingSearch",
           "ConnectionId": "OpenAIChatGPT"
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

5. Rebuild the solution to copy the settings to the Release output.

   ```powershell
   dotnet build .\AICore.sln -c Release
   ```

6. Start the API from the solution root. After the [health check](docs/getting-started.md#verify-the-local-setup) returns HTTP 200, start the Console from a separate PowerShell terminal.

   ```powershell
   # API
   dotnet run --project ".\Presentation\AICore.API\AICore.API.csproj" -c Release --no-build

   # Console
   dotnet run --project ".\Tools\AICore.Console\AICore.Console.csproj" -c Release --no-build
   ```

   Confirm that the Console shows **Provider** `OpenAI` and **Model** set to your selected ID. Enable the interactive scope and select **New conversation** (**Új beszélgetés** in Hungarian) to send the following prompt. With the seeded demo catalog, the expected match is `DEMO-01`. [Session setup](docs/configuration.md#session-storage-and-access)

   ```text
   Fekete férfi Nike pólót keresek XL méretben.
   ```

See the [OAuth session and model guide](docs/ai/llm-providers.md#chatgpt-oauth) for consent, sign-out, and account limits.

## Elasticsearch Integration

Clothing Search uses Elasticsearch for catalog lookup. The v2 profiles add full-text queries, typed filters, and ranked pages of matching variants. A saved conversation preserves validated criteria within its current history. Use `/next` to retrieve another page from that history. [Advanced clothing search](docs/ai/modules.md#advanced-clothing-search)

At API startup, the seed service verifies the dedicated AICore cluster and uses the selected seed profile. The default search profile remains `Legacy` for the five demo products and existing fixtures. Use `Development` to search the existing 1,000-family v2 catalog in interactive development, or `Benchmark` to select the separate 100-family catalog. [Elasticsearch setup](docs/getting-started.md#prepare-the-dedicated-elasticsearch-instance) · [Catalog profiles](docs/configuration.md#elasticsearch-clothing-catalog)

## Benchmark & MCP

The Benchmark CLI and MCP host run versioned fixtures through the public API. The two Legacy profiles measure stateless `/extract` requests against the five-product catalog. `clothing-search-v2` adds 40 one-turn search fixtures and `session-dialogue-v2` adds 12 four-turn conversations against the fixed Benchmark catalog. The v2 reports include deterministic variant and history checks, provider usage, and estimated costs. [Profiles and model-call plan](docs/benchmarking.md#v2-profiles-and-execution-plan)

After the Release build, list CLI profiles and publish the local stdio server for the project's `aicore_benchmark` Codex registration. In a trusted Codex session, call `list_benchmarks` to confirm discovery. [Benchmark guide](docs/benchmarking.md) · [Codex project configuration](.codex/config.toml)

```sh
dotnet run --project Tools/AICore.Benchmark -c Release --no-build -- list
dotnet publish Tools/AICore.MCP -c Release -o .artifacts/AICore.MCP
```

The [MCP tool reference](docs/benchmarking.md#mcp-server) lists the available tools and their inputs.

Starting or resuming a benchmark requires approval and may send fixture prompts to the configured external provider and incur costs.

### Benchmark-driven prompt optimization

Use the approved profile and compare saved baseline and candidate runs with matching measurement conditions. [Prompt and extraction evidence](docs/engineering-guidelines.md#mcp-usage) · [Comparison](docs/benchmarking.md#read-and-compare-results)

## AI Engineering Governance

Start with the root `AGENTS.md` and the instructions for affected directories. The Engineering Guidelines define the shared workflow, Qwen rules, search approval gate, and verification. Claude Code and GitHub Copilot use the same instruction chain. [Task routing](AGENTS.md#task-routing) · [Engineering Guidelines](docs/engineering-guidelines.md) · [Claude Code](CLAUDE.md) · [Copilot](.github/copilot-instructions.md)

## Repository Structure

```text
Application/     AICore.BusinessLogic, AICore.Modules
Common/          AICore.Configurations, AICore.Contracts, AICore.Localization, AICore.Sessions
Domain/          AICore.Domain
Infrastructure/  AICore.Elasticsearch, AICore.LLMClients
Presentation/    AICore.API
Tests/           AICore.Tests
Tools/           AICore.Benchmark, AICore.Console, AICore.MCP
docs/            Architecture, setup, and engineering guides
AICore.sln       Solution entry point
```

The Console creates and resumes authenticated conversations stored in SQLite. Enable the API's interactive session scope and provision its local key before opening chat. The Console menu manages saved conversations and the Workbench displays complete histories, model context, token usage, and local cost limits. [Console controls](docs/getting-started.md#use-the-console-chat) · [Session setup](docs/configuration.md#session-storage-and-access) · [Session tests](docs/getting-started.md#verify-session-storage-and-rest)

## Quick Start

1. Install Git, the .NET 10 SDK, and Ollama. Prepare the [dedicated AICore Elasticsearch instance](docs/getting-started.md#prepare-the-dedicated-elasticsearch-instance) before starting the API. [Download .NET 10](https://dotnet.microsoft.com/en-us/download/dotnet/10.0) · [Download Ollama](https://ollama.com/download)
2. Clone the repository.

   ```sh
   git clone https://github.com/BugFactoryX/AICore.git
   cd AICore
   ```

3. Select `OllamaConnectionQwen3` in `ActiveModules.Chat[0].ConnectionId` for this walkthrough. With Ollama running at `http://localhost:11434`, pull the model. Start the server with `ollama serve` if needed. [Configuration files](#configuration)

   ```sh
   ollama pull qwen3:8b
   ```

4. Build from the repository root.

   ```sh
   dotnet build AICore.sln -c Release
   ```

5. Start the API from the repository root. After the [health check](docs/getting-started.md#verify-the-local-setup) returns HTTP 200, start the Console from a separate terminal.

   ```sh
   # API
   dotnet run --project Presentation/AICore.API -c Release --no-build

   # Console
   dotnet run --project Tools/AICore.Console -c Release --no-build
   ```

   The API listens at `http://127.0.0.1:5000` with the supplied address. Enable the interactive scope before selecting **New conversation** (**Új beszélgetés** in Hungarian). Try `Fekete férfi Nike pólót keresek XL méretben.` with a model connection available for generation. [Session setup](docs/configuration.md#session-storage-and-access)

## Configuration

| File | Responsibility |
| --- | --- |
| [appsettings.json](Common/AICore.Configurations/Configurations/appsettings.json) | Loopback API address, culture, local Elasticsearch settings, and session settings |
| [active-modules.json](Common/AICore.Configurations/Configurations/active-modules.json) | Active chat modules and their connection IDs |
| [llm-connections.json](Common/AICore.Configurations/Configurations/llm-connections.json) | Provider, endpoint, model, authentication, and generation settings |
| [Benchmark profiles](Tools/AICore.Benchmark/Benchmarks/Profiles/) | Dataset selection, repetitions, parallelism, and time limits |

Rebuild after editing source settings so they are copied to the output. API keys, OAuth sessions, and benchmark results share a protected local data root outside Git. [Configuration and migration](docs/configuration.md#local-data-directory) · [API diagnostics](docs/configuration.md#api-diagnostics)

## Documentation

- [Getting Started](docs/getting-started.md) and [Configuration](docs/configuration.md)
- [Architecture](docs/architecture.md) and [API Reference](docs/api-reference.md)
- [Prompt Orchestration](docs/ai/orchestration.md), [AI Modules](docs/ai/modules.md), and [LLM Providers](docs/ai/llm-providers.md)
- [Benchmarking and MCP](docs/benchmarking.md) and [Engineering Guidelines](docs/engineering-guidelines.md)

## Current Limitations

- The API binds to loopback. Session REST endpoints and stateful chat require scope authentication. Stateless chat returns a single response per invocation. [API reference](docs/api-reference.md)
- ChatGPT OAuth depends on account eligibility, model availability, and provider usage limits. [OpenAI preview limits](https://developers.openai.com/siwc/token-sharing-open-source/preview-limitations)
- Benchmarks measure the complete API path. V2 reports include provider-reported token counts from the Benchmark session ledger. Partial runs can resume when their recorded runtime and evaluator revisions match. [Metrics](docs/benchmarking.md#read-and-compare-results) · [Resume behavior](docs/benchmarking.md#storage-and-resume)
