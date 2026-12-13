# Getting Started

Start with the [Quick Start](../README.md#quick-start) and choose a [model connection](../README.md#llm-providers). This guide covers the synthetic Compose catalog, protected Elasticsearch, Release publishing, and local verification.

## Start the local demo catalog

From the checkout, run `docker compose up -d`. The Compose service uses the official Elasticsearch 9.5.7 image and binds HTTP to `127.0.0.1:9200`. Docker Compose manages the container and data volume under its project name. The 1 GiB container limit lets Elasticsearch size the JVM for the small demo catalog. Use Docker Engine 28 or newer for loopback port isolation. [Elasticsearch Docker setup](https://www.elastic.co/docs/deploy-manage/deploy/self-managed/install-elasticsearch-docker-basic) · [Docker port publishing](https://docs.docker.com/engine/network/port-publishing/)

The API selects `iacore-clothing-products-v1` and creates its five synthetic products on first start. The single-node Compose opt-in and the catalog ownership marker authorize the create-only seed. An existing unmarked instance can serve a compatible concrete v1 index read-only. If it has no compatible index, start Compose on its own port.

When 9200 is already in use, choose a free port in `AICORE_ELASTICSEARCH_PORT` for Compose and set `Elasticsearch__Endpoint` to the matching HTTP loopback URL in the API process. Keep the existing instance and its data in place.

## Prepare the dedicated Elasticsearch instance

Use the protected setup for v2 catalogs and HTTPS connections. Use the official `docker.elastic.co/elasticsearch/elasticsearch:9.5.7` image with a dedicated data volume. For Legacy, choose a free loopback port. V2 uses the approved `aicore-cluster` at `https://127.0.0.1:9201`. Keep the existing container, certificate, and volume when restarting a provisioned AICore instance.

For a fresh instance, enable Elasticsearch security and HTTP TLS. Issue a certificate with the loopback IP in its subject alternative names, mount its PKCS#12 keystore read-only, and publish the dedicated container on the selected loopback port. The current local setup stores the keystore in `Secrets/elasticsearch-http.p12` under the protected data root. Follow the [Elasticsearch HTTPS setup](https://www.elastic.co/docs/deploy-manage/security/set-up-basic-security-plus-https) and [certificate tool reference](https://www.elastic.co/docs/reference/elasticsearch/command-line-tools/certutil).

Use an Elasticsearch API key with cluster `monitor` and the exact catalog privileges documented in the [configuration guide](configuration.md#elasticsearch-clothing-catalog). Store its encoded value under the matching credential path in the external [secrets file](configuration.md#local-data-directory). Set `Elasticsearch.Endpoint` to the HTTPS address and enter the verified `ClusterName`, `ClusterUuid`, and `CertificateSha256` in the existing `appsettings.json`, then rebuild the API.

The protected Legacy startup uses the existing typed seed lifecycle. To prepare a v2 catalog using the corresponding restricted key, run the API command `--prepare-catalog Development` or `--prepare-catalog Benchmark`. Use the same HTTPS verification to inspect `/`, `/<selected-index>/_mapping`, and `/<selected-index>/_count`. [Catalog commands](configuration.md#elasticsearch-clothing-catalog)

## Publish and run

From the repository root, publish the API and console.

```sh
dotnet publish Presentation/AICore.API -c Release
dotnet publish Tools/AICore.Console -c Release
```

The API build and publish outputs include `clothing-search.system-prompt.md` and `clothing-search-v2.system-prompt.md` under `Modules/ClothingSearch/Prompts`. The module loads the prompt for the selected search profile relative to the application base directory.

From the repository root in one terminal, enter the API publish directory and start the host.

```sh
cd Presentation/AICore.API/bin/Release/net10.0/publish
dotnet AICore.API.dll
```

After the [API health check](#verify-the-local-setup) returns HTTP 200, enter the console publish directory from the repository root in another terminal and start the client.

```sh
cd Tools/AICore.Console/bin/Release/net10.0/publish
dotnet AICore.Console.dll
```

Each package reads its own `Configurations/` directory. Keep the API and client copies of `Api.BaseUrl` aligned. For source changes to shared runtime settings, use the [configuration inventory](configuration.md#file-locations) and rebuild or republish the affected hosts.

The hosts use the current user's private data root by default. Override it only when the hosts need an existing data directory elsewhere. Choose the active model connection and complete its authentication before sending a prompt. [Local data directory](configuration.md#local-data-directory) · [Connection settings](configuration.md#active-module-and-model-connection)

## Run with the isolated Windows runtime

To test a separate x64 .NET 10 and ASP.NET Core 10 runtime, build from the checkout with the installed SDK and resolve `dotnet.exe` under your alternate runtime directory.

```powershell
dotnet build .\AICore.sln -c Debug
$runtime = Read-Host 'Directory of the alternate .NET 10 runtime'
$aicoreDotnet = Join-Path $runtime 'dotnet.exe'
& $aicoreDotnet --list-runtimes
```

Both `Microsoft.NETCore.App 10.0.x` and `Microsoft.AspNetCore.App 10.0.x` should resolve from that directory. Set `$aicoreDotnet` in each terminal, prepare the [local catalog](#start-the-local-demo-catalog), and start the API. [Microsoft runtime discovery](https://learn.microsoft.com/en-us/dotnet/core/runtime-discovery/troubleshoot-app-launch)

```powershell
& $aicoreDotnet .\Presentation\AICore.API\bin\Debug\net10.0\AICore.API.dll
```

Wait for the API to listen. In the second terminal, check for HTTP 200 and start the Console. Both hosts use the packaged `Api.BaseUrl` setting. The address below is the current default.

```powershell
(Invoke-WebRequest -UseBasicParsing 'http://127.0.0.1:5000/api/health').StatusCode
& $aicoreDotnet .\Tools\AICore.Console\bin\Debug\net10.0\AICore.Console.dll
```

The Console displays the active module and model when it reaches the main menu. Choose **Exit** to close the Console and press Ctrl+C in the API terminal to stop the server. Startup and the health check do not send a model prompt.

### Debug in Visual Studio

Open `AICore.sln` in Visual Studio 2026. With the Debug build running from PowerShell, select **Debug > Attach to Process** (Ctrl+Alt+P) and attach to the local `dotnet.exe` process for `AICore.API.dll` or `AICore.Console.dll`. If several processes have the same name, identify the two AICore processes by command line and PID. [Visual Studio debugger documentation](https://learn.microsoft.com/en-us/visualstudio/debugger/attach-to-running-processes-with-the-visual-studio-debugger)

For F5, start a new Visual Studio instance from PowerShell with `DOTNET_ROOT_X64` set in that shell. The generated x64 application executables inherit this runtime selection. [Microsoft .NET environment variables](https://learn.microsoft.com/en-us/dotnet/core/tools/dotnet-environment-variables)

```powershell
Set-Location -LiteralPath 'C:\Biztonsági mentések\Projekt\AICore'
$env:DOTNET_ROOT_X64 = Split-Path -Parent $aicoreDotnet
devenv.exe .\AICore.sln
```

Run the command from a Visual Studio Developer PowerShell. Select `AICore.API` as the startup project and use the `AICore.API` project profile. To debug the Console with F5, keep the API running in its own terminal and select `AICore.Console` as the startup project. In **Debug > Windows > Modules**, confirm that `System.Private.CoreLib.dll` resolves under the alternate runtime. [Visual Studio Modules window](https://learn.microsoft.com/en-us/visualstudio/debugger/how-to-use-the-modules-window)

## Use the console chat

Set `Sessions.Enabled` to `true` on the API. The API initializes a private key for a fresh Interactive scope. Start the Console as the same OS user with the same data root. Choose **New conversation** or open one in **Saved conversations**. The saved list shows the title, state, and last update. It also lets you rename, archive, reopen, or permanently delete a session after confirmation. Archived sessions can be read and must be reopened before sending a prompt. [Session storage and access](configuration.md#session-storage-and-access)

Select an active module when the menu offers more than one. A saved conversation opens in its most recently used history on a fresh Console start. The Workbench shows the selected route and live SignalR state. The API supplies the saved transcript and chooses what enters the model context. Page through each history to read its original messages.

| Keys and commands | Action |
| --- | --- |
| Enter, Left/Right, Home/End | Send the message or move the draft cursor. Enter backend commands such as `/extract` and the v2 `/next` directly. Use `//` to send a Console command name as prompt text. |
| PgUp/PgDn, Shift+PgUp/PgDn, Ctrl+Home/End | Scroll a page or three lines, or jump to the beginning or end of the loaded messages. Press PgUp at the top to load older messages from the API. |
| F1 or `/help` | Open help. |
| F2 or `/metrics` | Show token totals, estimated costs, and local limits for the session and selected history. The estimate comes from the local ledger. |
| F3 or `/details` | Show the selected history's route, the latest request's context, and its stored status. Check an unresolved request by its original ID. |
| F4 or `/history` | Browse the main history and its sub-histories. Move with Up/Down and press Enter to select a history. |
| F5 or `/new` | Create a new conversation and keep the previous one in the saved list. |
| Esc, F10 or `/exit` | Press Esc to cancel an active request or go back. Use F10 or `/exit` to return to the main menu. |

After a connection loss, the Console checks the stored outcome by request ID. It reconnects for a new prompt when you send one explicitly. F2 shows unreported and uncertain usage separately, and F3 uses the latest available measurements for context utilization.

## Verify the local setup

With the API running, use these requests to check the default address. On Windows PowerShell, use `curl.exe` if `curl` resolves to an alias.

```sh
curl -i http://127.0.0.1:5000/api/health
curl -fsS http://127.0.0.1:5000/api/modules/active
curl -fsS http://127.0.0.1:5000/openapi/v1.json
```

- Health should return HTTP 200. This confirms the API is listening.
- With the supplied single-module configuration, the active-module endpoint should return one entry for `ClothingSearch` and its provider and `ModelId`. Expect `OpenAI` with the supplied configuration or `Ollama` and `qwen3:8b` after selecting the local connection. The Console menu displays these same values.
- OpenAPI should describe the REST endpoints. Send the example prompt from your provider's Quick Start to verify the SignalR and model path separately from metadata and model discovery.

To check localization, set `Localization.DefaultCulture` in the console output copy of `Configurations/appsettings.json` to `en` or `ru` and restart the console. The sample catalogue and system prompt are independent of this setting.

| Symptom | Check |
| --- | --- |
| Build cannot restore packages | Check access to nuget.org. [NuGet.Config](../NuGet.Config) maps the required package families, and [Directory.Packages.props](../Directory.Packages.props) pins their versions through Central Package Management. |
| API stops during startup | Check the packaged JSON, the Compose service or verified HTTPS cluster, and the catalog and data-root errors in the startup log. |
| Console cannot reach the API or open a session | Check health and confirm both hosts use the same `Api.BaseUrl`, interactive scope, and private local data root. [Session setup](configuration.md#session-storage-and-access) |
| Metadata works but chat fails | Check the configured Elasticsearch endpoint and its catalog with a read-only count. For Ollama, check the server and run `ollama list`. For OAuth, run `--chatgpt-models` as the API's OS user and consult the [OAuth session guide](ai/llm-providers.md#chatgpt-oauth). See the [chat error codes](api-reference.md#errors-and-cancellation). |

## Verify session storage and REST

Run the session tests from the solution root with the .NET 10 SDK and ASP.NET Core runtime available.

```powershell
dotnet test .\AICore.sln -c Release
```

The tests use owner-only temporary SQLite databases, synthetic keys and provider payloads, and real loopback HTTP and SignalR. They cover multi-turn context, branch isolation, concurrent budget reservations, provider usage, schema migration, restart recovery, backup restoration, and request replay. The Console tests exercise the saved-session workflow, paging, sub-histories, cancellation, local limits, and Spectre rendering with scripted input. `ClothingSessionTests` checks that follow-up filters can use earlier user evidence and cannot use assistant messages as evidence. [Console tests](../Tests/AICore.Tests/Sessions/ConsoleSessionTests.cs) · [Clothing session regression](../Tests/AICore.Tests/Sessions/ClothingSessionTests.cs)

## Deferred operations task for the machine-wide runtime

The system-wide x64 and x86 .NET Runtime and ASP.NET Core Runtime are still at 10.0.11. The machine-wide part of P1/2 remains open. During an approved maintenance window, a Windows administrator can apply the official Microsoft 10.0.16 installers for those two frameworks and both installed architectures. Keep earlier .NET major versions installed. [Microsoft .NET 10 downloads](https://dotnet.microsoft.com/en-us/download/dotnet/10.0)

Inventory the existing runtimes and running .NET applications before servicing the machine. Afterwards, use `dotnet.exe --list-runtimes` from both `Program Files\dotnet` and `Program Files (x86)\dotnet` to verify 10.0.16 and compare the other runtime versions. Check affected applications, rebuild `AICore.sln` in Release, and run `dotnet list AICore.sln package --vulnerable --include-transitive`. Verify AICore API startup and the generation-free OpenAI `GET /v1/models` request from the machine runtime before closing the remaining item.

## Benchmark the chat path

The [Benchmark CLI and MCP guide](benchmarking.md) covers profile discovery, approved live runs, and interpretation of saved results. Use the [regression evidence rules](engineering-guidelines.md#ai-and-search-regression-testing) to choose between a deterministic test, a catalog check, and a conversation through the API.
