<div align="center">
  <img src="docs/assets/aicore-banner.svg" alt="AICore" width="100%">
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

Install [Git](https://git-scm.com/downloads), the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0), and [Docker with Compose](https://docs.docker.com/compose/install/).

```bash
git clone https://github.com/BugFactoryX/AICore.git
cd AICore
docker compose up -d
dotnet build AICore.sln
```

The Compose service starts a loopback-only Elasticsearch instance for the synthetic demo catalog. On first startup, AICore prepares private local storage and seeds five demo products into that catalog.

The included module uses **ChatGPT OAuth** by default. Sign in with an eligible account before sending a prompt. For Ollama or an OpenAI API key, choose the supplied connection as described in [LLM Providers](#llm-providers). To try the Console conversation below, set `Sessions.Enabled` to `true` in the [shared settings file](Common/AICore.Configurations/Configurations/appsettings.json) before starting the API. AICore prepares the private session key on first use.

```bash
dotnet run --project Presentation/AICore.API --no-build -- --chatgpt-login
dotnet run --project Presentation/AICore.API
```

Wait for the API to listen on `http://127.0.0.1:5000`. Run the Console in another terminal from the checkout.

```bash
dotnet run --project Tools/AICore.Console
```

Select **Új beszélgetés** (**New conversation**) and enter `Fekete férfi Nike pólót keresek XL méretben.` The demo catalog contains the matching product `DEMO-01`.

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

The automated suite uses synthetic providers and isolated test data. Live benchmark runs use the configured API, catalog, and model, and may consume provider quota.

## Benchmark and MCP

With the API running against the Legacy catalog, list profiles and select a single smoke case.

```bash
dotnet run --project Tools/AICore.Benchmark -- list
dotnet run --project Tools/AICore.Benchmark -- run clothing-smoke --case black-nike-xl --parallelism 1
dotnet publish Tools/AICore.MCP -c Release -o .artifacts/AICore.MCP
```

The project Codex configuration loads the published MCP server. See the [benchmark guide](docs/benchmarking.md) for catalog selection, run approvals, Unix permissions, and saved results.

## Documentation

[Getting Started](docs/getting-started.md) · [Configuration](docs/configuration.md) · [Architecture](docs/architecture.md) · [API Reference](docs/api-reference.md) · [AI Modules](docs/ai/modules.md) · [LLM Providers](docs/ai/llm-providers.md) · [Benchmarking & MCP](docs/benchmarking.md)
