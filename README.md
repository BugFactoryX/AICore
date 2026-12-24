<div align="center">
  <img src="docs/assets/aicore-banner.svg" alt="AICore modular .NET AI platform banner connecting models, the catalog and conversations" width="100%">
  <h1>AICore</h1>
  <p>AICore is a modular .NET 10 platform for LLM orchestration with OpenAI and Ollama. Its reference catalog module validates search criteria extracted from natural language and queries Elasticsearch.</p>
  <p>
    <img alt=".NET 10" src="https://img.shields.io/badge/.NET-10-512BD4?style=flat-square">
    <img alt="ASP.NET Core" src="https://img.shields.io/badge/ASP.NET_Core-API-285B9F?style=flat-square">
    <img alt="Elasticsearch" src="https://img.shields.io/badge/Elasticsearch-Catalog-087E8B?style=flat-square">
    <img alt="MCP" src="https://img.shields.io/badge/MCP-stdio-364A63?style=flat-square">
  </p>
  <p><a href="#quick-start">Quick Start</a> · <a href="#console-application">Console</a> · <a href="#llm-providers">Providers</a> · <a href="#benchmark-and-mcp">Benchmark &amp; MCP</a> · <a href="#documentation">Docs</a></p>
</div>

## Quick Start

Install [Git](https://git-scm.com/downloads), the [.NET 10 SDK and ASP.NET Core runtime](docs/getting-started.md#check-the-net-runtime), and [Docker with Compose](https://docs.docker.com/compose/install/). Use Docker Engine 28 or newer for loopback port isolation.

```bash
git clone https://github.com/BugFactoryX/AICore.git
cd AICore
docker compose up -d
dotnet build AICore.sln
```

Compose provides a loopback Elasticsearch instance for the synthetic **Legacy** catalog. The API seeds five demo products into a fresh catalog. For V2 search or benchmarks, prepare a [dedicated catalog](docs/getting-started.md#prepare-the-dedicated-elasticsearch-instance).

Choose a [model connection](#llm-providers). For saved conversations in the Console, set `Sessions.Enabled` to `true` in the [shared settings file](Common/AICore.Configurations/Configurations/appsettings.json) before starting the API.

If you use the default **ChatGPT OAuth** connection, sign in with an eligible account.

```bash
dotnet run --project Presentation/AICore.API -- --chatgpt-login
```

Start the API with the chosen connection.

```bash
dotnet run --project Presentation/AICore.API
```

Wait for the API to listen on `http://127.0.0.1:5000`. Run the Console in another terminal from the checkout.

```bash
dotnet run --project Tools/AICore.Console
```

Select **Új beszélgetés** (**New conversation**) and enter `Fekete férfi Nike pólót keresek XL méretben.` The demo catalog contains `DEMO-01` for that search. Use the [local setup checks](docs/getting-started.md#verify-the-local-setup) to verify API startup and model access.

## Key Features

- **Modular AI orchestration** through an ASP.NET Core API and a shared model interface for OpenAI and Ollama.
- **ChatGPT OAuth** for eligible accounts, alongside API-key and local model connections.
- **Catalog search and structured extraction** with validated criteria, preferences, and exclusions.
- **Saved conversations** with authenticated session storage and separate histories.
- **AI benchmarking** through a CLI and a stdio Model Context Protocol (MCP) server. MCP clients can inspect versioned benchmark results and start operator-approved runs.

## Console Application

The Console shows the active module and model and opens new or saved conversations.

<p align="center">
  <img src="docs/assets/console/main-menu.png" alt="AICore Console main menu showing the active module, provider, and model" width="680">
</p>

<details>
<summary>See a search and an isolated benchmark result</summary>

<p align="center">
  <img src="docs/assets/console/chat-example.png" alt="AICore Console conversation finding DEMO-01 in the demo catalog" width="800">
  <img src="docs/assets/console/benchmark-results.png" alt="AICore benchmark CLI results from a single demo case" width="800">
</p>

The chat capture reopens a saved search. Both examples use the running application, a seeded test catalog, and a deterministic local model fixture.

</details>

<a name="chatgpt-oauth-quick-start"></a>

## LLM Providers

| Provider | Setup |
| --- | --- |
| Ollama | Start Ollama, run `ollama pull qwen3:8b`, and select `OllamaConnectionQwen3`. |
| OpenAI · API key | Select `OpenAI` and supply its API key through the [local secret source](docs/configuration.md#active-module-and-model-connection). |
| OpenAI · ChatGPT OAuth | Select `OpenAIChatGPT` and sign in with an eligible account. |

Select the connection in [active-modules.json](Common/AICore.Configurations/Configurations/active-modules.json). The [provider guide](docs/ai/llm-providers.md) covers custom models and endpoints.

```bash
dotnet run --project Presentation/AICore.API -- --chatgpt-login
dotnet run --project Presentation/AICore.API -- --chatgpt-models
```

## Architecture

The ASP.NET Core API follows Clean Architecture. Application modules orchestrate requests through typed contracts, and infrastructure adapters handle model calls and Elasticsearch queries.

```mermaid
flowchart LR
    Console["Console"] --> API["ASP.NET Core API"]
    Agent["MCP client"] --> MCP["MCP server"] --> Bench["Benchmark runner"]
    Bench --> API
    API --> Module["AI modules"]
    Module --> Models["OpenAI / Ollama"]
    Module --> Search["Elasticsearch catalog"]
    API --> Sessions["Local SQLite sessions"]
```

## Testing

```bash
dotnet test AICore.sln -c Release
```

The tests use synthetic providers and isolated test data.

The [solution validation workflow](.github/workflows/validate.yml) runs restore, Release build, tests and committed-diff checks on Windows and Linux with the .NET 10 SDK.

## Benchmark and MCP

List the packaged profiles and build the MCP server to discover and inspect benchmark evidence.

```bash
dotnet run --project Tools/AICore.Benchmark -- list
dotnet publish Tools/AICore.MCP -c Release -o .artifacts/AICore.MCP
```

Open a new Codex session in the project and call `list_benchmarks` to check discovery. The [benchmark guide](docs/benchmarking.md) covers a single-case Legacy smoke run, V2 setup, MCP permissions, and saved results. Live runs use the configured model and require [approval for the target and budget](docs/engineering-guidelines.md#mcp-usage).

## Documentation

[Getting Started](docs/getting-started.md) · [Configuration](docs/configuration.md) · [Architecture](docs/architecture.md) · [API Reference](docs/api-reference.md) · [AI Modules](docs/ai/modules.md) · [LLM Providers](docs/ai/llm-providers.md) · [Benchmarking & MCP](docs/benchmarking.md) · [Contributing](AGENTS.md)

## Related Projects

- [AIEngineeringPatterns](https://github.com/BugFactoryX/AIEngineeringPatterns) — Runnable C# lessons on LLM provider abstraction, structured output, tool calling, Model Context Protocol, retrieval and conversation memory.
