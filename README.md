# IACore
A modular AI platform built with .NET and Clean Architecture, designed for LLM orchestration, extensible AI modules, plugin based execution, and configurable multi model integration.

## Development guidelines

See [AGENTS.md](AGENTS.md) for repository-wide developer and agent rules and
the [Engineering Guidelines](docs/engineering-guidelines.md) for C#,
architecture, configuration, and verification standards.

## Chat flow

The console reads active module metadata over REST and sends a `ChatRequestDto`
to the `Chat` method on the SignalR hub at `/hubs/chat`. `IACore.Contracts` owns
the shared routes, DTOs and chat error codes. `ChatFeature` maps the request to
`ChatPrompt`, then `PromptOrchestrator` calls the injected `IChatModule`.
`ClothingSearchModule` reads its packaged Markdown system prompt and adds the
fictional catalogue before calling `ILLMClient`. The registered Ollama adapter
maps the internal LLM DTOs to and from the provider's [chat API](https://docs.ollama.com/api/chat).

## Build and run

Use the .NET 10 SDK or newer. For a live response, make the configured model
available on a running Ollama server. The default configuration uses
`qwen3:8b` at `http://localhost:11434`.

Build the solution with `dotnet build IACore.sln -c Release`. To run from the
repository root, start the API first.

```sh
dotnet run --project Presentation/IACore.API
```

In another terminal, run the console.

```sh
dotnet run --project Tools/IACore.Console
```

In an interactive terminal, select **Beszélgetés** and enter
`Fekete férfi Nike pólót keresek XL méretben.` The matching fictional item is
`DEMO-01`.

Publish both hosts with `dotnet publish Presentation/IACore.API -c Release`
and `dotnet publish Tools/IACore.Console -c Release`. The default output for
each host is its `bin/Release/net10.0/publish/` directory. Run `dotnet IACore.API.dll`
in the API's publish directory and `dotnet IACore.Console.dll` in the console's.

The API listens on the loopback address configured by `Api.BaseUrl`. The default
address is `http://127.0.0.1:5000`. Keep the API on loopback while application
authentication is absent.

| Endpoint | Response |
| --- | --- |
| `GET /api/health` | HTTP 200 when the API is listening. |
| `GET /api/modules/active` | An array containing one `ActiveModuleDto` with the module ID, provider and model ID. |
| `GET /openapi/v1.json` | OpenAPI document for the REST endpoints. |
| `/hubs/chat` | SignalR `Chat(ChatRequestDto)` returns one `ChatResponseDto` with text or a typed error code. |

The console stops its SignalR connection when a chat is cancelled. The API
passes the hub's connection-abort token through the module to the outgoing
provider request.

## Configuration

| File | Settings | Host |
| --- | --- | --- |
| [`appsettings.json`](Tools/IACore.Configurations/Configurations/appsettings.json) | `Api.BaseUrl` sets the loopback address, and `Localization.DefaultCulture` sets the display language. | API, console |
| [`active-modules.json`](Tools/IACore.Configurations/Configurations/active-modules.json) | `ActiveModules.Chat` selects one registered module by `Id` and assigns its `ConnectionId`. | API |
| [`llm-connections.json`](Tools/IACore.Configurations/Configurations/llm-connections.json) | `LLMConnections` defines one model per connection, with its provider, endpoint, authentication mode and applicable model settings. | API |

The [Configurations project](Tools/IACore.Configurations/IACore.Configurations.csproj)
owns the runtime JSON files. Both hosts load `Configurations/appsettings.json`
relative to their executable using `AppSettings.Load()`. The loaders check the
JSON shape before the hosts bind typed .NET options. Each backend file may
contain only its owning `SectionName` at the root.

The API validates module and connection IDs without regard to case before
listening. An enabled Ollama connection requires `AuthenticationType: "None"`,
a non-empty `ModelId`, finite non-negative `Temperature`, and positive integers
for `MaxTokens` and `TimeoutSeconds`. The supplied Ollama timeout is 300 seconds.
Add another Ollama model as a separate entry in `LLMConnections`, then reference
its ID from `ActiveModules.Chat`. The OpenAI adapter and ChatGPT OAuth session
code are present in Infrastructure. The session store uses per-user application
data with user-scoped DPAPI on Windows and private file permissions on Unix.
The API registers Ollama and accepts only Ollama as an enabled provider. The
supplied OpenAI connection is disabled.

Build and publish copy the shared `appsettings.json` to `Configurations/` for
both hosts. Only the API package also includes the two backend JSON files and
`Modules/ClothingSearch/Prompts/clothing-search.system-prompt.md`. When running
from separate output directories, apply changes to the common API address to
both copies of `appsettings.json`.

## Console languages

Set `Localization.DefaultCulture` to `hu` for Hungarian, `en` for English, or
`ru` for Russian. Both hosts use the configured culture. The shipped settings
use `hu`, and the default when `Localization` is omitted is `en`. The
[Localization project](Common/IACore.Localization/IACore.Localization.csproj)
contains the neutral English RESX resources and the Hungarian and Russian
translations. The API uses them for active-module and culture startup errors. The console
uses them for labels, chat error codes and connection feedback.

## NuGet restore

IACore uses Central Package Management. The repository [NuGet configuration](NuGet.Config)
maps the Microsoft, System and Spectre packages to nuget.org.

## Verification

Start the API and console from their Release or published directories. Verify
the REST endpoints, the OpenAPI document and a chat request. To check console
localization, edit `Localization.DefaultCulture` in the console output copy of
`Configurations/appsettings.json`. A live response requires the configured Ollama
server and model.
