<h1 align="center">IACore</h1>

<p align="center"><strong>Modular AI Orchestration Platform</strong></p>
<p align="center">A .NET platform that connects task-specific AI modules to configured language models through a shared chat API.</p>

<p align="center">
  <img alt=".NET 10" src="https://img.shields.io/badge/.NET-10-512BD4?style=flat-square">
  <img alt="C#" src="https://img.shields.io/badge/C%23-512BD4?style=flat-square">
  <img alt="Clean Architecture" src="https://img.shields.io/badge/Clean%20Architecture-1D4ED8?style=flat-square">
  <img alt="ASP.NET Core" src="https://img.shields.io/badge/ASP.NET%20Core-1D4ED8?style=flat-square">
  <img alt="SignalR" src="https://img.shields.io/badge/SignalR-1D4ED8?style=flat-square">
  <img alt="Ollama" src="https://img.shields.io/badge/Ollama-146B57?style=flat-square">
</p>

<p align="center">
  <a href="#quick-start">Quick Start</a> ·
  <a href="#architecture">Architecture</a> ·
  <a href="#llm-providers">LLM Providers</a> ·
  <a href="docs/api-reference.md">API Reference</a> ·
  <a href="#documentation">Documentation</a>
</p>

## Overview

IACore gives AI workflows a shared entry point. Clients submit a prompt over SignalR, and the API routes it to the configured chat module. The module supplies task context and calls a model through a provider interface. This lets module code own prompt composition while infrastructure handles the provider's HTTP protocol.

The current API runs one active chat module against one model connection. The included Clothing Search demo shows how a module can answer questions using its own prompt and data.

## Key Features

| Capability | What ships today |
| --- | --- |
| Modular AI workflows | Chat modules implement a shared contract and register with the API. Configuration selects one active module. |
| Prompt orchestration | The application validates incoming prompts and dispatches them to the active module. |
| Provider abstraction | Modules use `ILLMClient`. The selected adapter translates requests and responses at the provider boundary. |
| Typed configuration | Shared JSON controls the local API address and culture. Backend JSON selects the module and its model connection. |
| Client communication | SignalR handles chat, REST exposes health and active-module metadata, and OpenAPI describes the REST endpoints. |
| Localization | English, Hungarian, and Russian resources cover the console UI and selected API startup errors. |
| Benchmarking | A CLI and a local stdio MCP server run versioned chat and extraction workloads through the same chat API. MCP also exposes saved-case inspection and run comparison. |

## Architecture

The ASP.NET Core API wires together application logic, runtime settings, and infrastructure adapters. Common contains shared configuration, contracts, and localization resources.

```mermaid
flowchart TB
    accTitle: IACore architecture
    accDescr: The console and benchmark use the API over REST and SignalR. The API composes the application, the configured model adapter, and the Elasticsearch adapter. Runtime settings are shared through Common.
    Console["Console client"] -->|REST and SignalR| API["Presentation · ASP.NET Core API"]
    Benchmark["Benchmark runner"] -->|REST and SignalR| API
    MCP["MCP stdio host"] -->|delegates to| Benchmark
    Console -.->|loads| Config["Common · Runtime configuration"]
    Benchmark -.->|loads API address| Config
    API -.->|loads| Config
    Console -.->|uses| Common["Common · Contracts and localization"]
    API --> App["Application · Chat and modules"]
    API -->|registers| Infra["Infrastructure · LLM adapters"]
    API -->|registers| Search["Infrastructure · Elasticsearch adapter"]
    Search -->|implements IClothingProductSearch| App
    Search -->|catalog queries| Catalog["Elasticsearch"]
    App --> Domain["Domain · ChatPrompt"]
    App -.->|uses chat contracts| Common
    Infra -->|implements ILLMClient| App
    Infra -->|HTTP| Provider["LLM provider · Ollama or OpenAI"]
```

See the [project dependencies and component responsibilities](docs/architecture.md).

## Chat Execution Flow

The console reads active-module metadata over REST at startup. Each chat invocation then follows this path and returns a single response.

```mermaid
%%{init: {"sequence": {"diagramMarginX": 12, "width": 82, "height": 42, "actorMargin": 15, "messageMargin": 24, "mirrorActors": false}}}%%
sequenceDiagram
    accTitle: Chat request and response
    accDescr: A user prompt travels through SignalR to the clothing module. Ollama extracts search conditions, Elasticsearch finds matching products, and the API returns the result.
    participant User
    participant Console
    participant Hub as SignalR<br/>ChatHub
    participant Feature as ChatFeature
    participant Orch as Prompt<br/>Orchestrator
    participant Module as Clothing<br/>SearchModule
    participant Client as ILLMClient<br/>OllamaClient
    participant Ollama
    participant Search as Elasticsearch
    User->>Console: Prompt
    Console->>Hub: Chat
    Hub->>Feature: ExecuteAsync
    Feature->>Orch: ChatPrompt
    Orch->>Module: IChatModule<br/>ExecuteAsync
    Module->>Search: Catalog field values
    Search-->>Module: Facets
    Module->>Client: ChatAsync
    Client->>Ollama: POST /api/chat
    Ollama-->>Client: Model text
    Client-->>Module: Extracted conditions
    Module->>Search: Validated search conditions
    Search-->>Module: Matching products
    Module-->>Orch: Response
    Orch-->>Feature: Response
    Feature-->>Hub: Response
    Hub-->>Console: ChatResponseDto
    Console-->>User: Display reply
```

See the [API reference](docs/api-reference.md) for request fields, error codes, and cancellation behavior.

## LLM Providers

| Provider | Integration | Availability in the API |
| --- | --- | --- |
| Ollama | Native HTTP chat adapter | **Active.** The default connection uses `qwen3:8b`. |
| OpenAI / ChatGPT | Responses adapter with API-key or browser-based ChatGPT authentication | **Opt-in.** Enable and select the supplied OpenAI connection to use it. |

See the [provider guide](docs/ai/llm-providers.md) for the Ollama and OpenAI connection and authentication modes.

## AI Modules

[Clothing Search](docs/ai/modules.md#clothing-search) is the included demo. Both chat modes use the model to extract search conditions and Elasticsearch to find matching fictional products. `/extract <request>` returns a versioned extraction result with the matching IDs. The [module guide](docs/ai/modules.md) describes the two modes and extension points.

## Technology Stack

| Area | Technology |
| --- | --- |
| Runtime and language | .NET 10 and C# |
| Architecture | Clean Architecture with ASP.NET Core dependency injection |
| API and contracts | ASP.NET Core controllers, SignalR, and OpenAPI |
| Terminal UI | Spectre.Console |
| LLM integration | Ollama and OpenAI through typed HTTP clients |
| Runtime settings | JSON and typed .NET Options |
| Localization | RESX resources |
| Benchmark integration | SignalR over WebSockets and the .NET MCP SDK over stdio |

## Repository Structure

```text
IACore/
├── Application/      Chat feature, prompt orchestration, and AI modules
├── Common/           Shared configuration, API contracts, and localization resources
├── Domain/           Chat prompt model
├── Infrastructure/   LLM adapters, provider authentication, and Elasticsearch
├── Presentation/     ASP.NET Core API and chat hub
├── Tools/            Console, Benchmark CLI, and MCP host
├── docs/             Technical documentation and engineering guidelines
└── IACore.sln        .NET solution
```

## Quick Start

1. Install Git, the [.NET 10 SDK](https://dotnet.microsoft.com/en-us/download/dotnet/10.0), and [Ollama](https://ollama.com/download). Use an interactive terminal for the console.
2. Clone the repository.

   ```sh
   git clone https://github.com/BugFactoryX/IACore.git
   cd IACore
   ```

3. Start Ollama at `http://localhost:11434`. If it is not already running, launch it in a separate terminal, then pull the default model from your working terminal.

   ```sh
   ollama serve
   ```

   ```sh
   ollama pull qwen3:8b
   ```

4. Build the solution from the repository root.

   ```sh
   dotnet build IACore.sln -c Release
   ```

5. Confirm the [local Elasticsearch endpoint](docs/configuration.md#elasticsearch-clothing-catalog) is running and [import the demo catalog](docs/getting-started.md#import-the-clothing-catalog).

   ```sh
   dotnet Presentation/IACore.API/bin/Release/net10.0/IACore.API.dll --import-clothing-catalog Common/IACore.Configurations/Data/clothing-products.json
   ```

6. Start the API at `http://127.0.0.1:5000`.

   ```sh
   dotnet run --project Presentation/IACore.API -c Release --no-build
   ```

7. From a second terminal at the repository root, start the console.

   ```sh
   dotnet run --project Tools/IACore.Console -c Release --no-build
   ```

8. Select **Beszélgetés** (Chat) and enter the example below. The matching fictional catalogue item is `DEMO-01`.

   ```text
   Fekete férfi Nike pólót keresek XL méretben.
   ```

See [Getting Started](docs/getting-started.md) for publishing, endpoint checks, and troubleshooting.

## Configuration

| File | Responsibility |
| --- | --- |
| [`appsettings.json`](Common/IACore.Configurations/Configurations/appsettings.json) | Shared local API address and culture, plus the API's Elasticsearch settings. |
| [`active-modules.json`](Common/IACore.Configurations/Configurations/active-modules.json) | The API's active chat module and its connection ID. |
| [`llm-connections.json`](Common/IACore.Configurations/Configurations/llm-connections.json) | Backend provider endpoints, model IDs, and connection options. |

See the [configuration guide](docs/configuration.md) for file locations, validation, and selecting a different Ollama model.

## Documentation

| Guide | Covers |
| --- | --- |
| [Architecture](docs/architecture.md) | Component responsibilities and project references |
| [Getting Started](docs/getting-started.md) | Local development, publishing, and smoke checks |
| [Configuration](docs/configuration.md) | Runtime files, typed options, and localization |
| [LLM Providers](docs/ai/llm-providers.md) | Provider availability and adapter behavior |
| [AI Modules](docs/ai/modules.md) | Module execution, the Clothing Search demo, and extension points |
| [API Reference](docs/api-reference.md) | REST endpoints, SignalR methods, and shared contracts |
| [Benchmarking and MCP](docs/benchmarking.md) | Benchmark CLI, MCP tools, result storage, and metrics |
| [Engineering Guidelines](docs/engineering-guidelines.md) | Architecture, security, and engineering standards |
| [Agent Governance](AGENTS.md) | Repository-wide agent instructions |
