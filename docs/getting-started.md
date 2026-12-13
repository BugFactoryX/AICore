# Getting Started

Follow the [Ollama Quick Start](../README.md#quick-start) for the shipped local connection or the [OpenAI – ChatGPT OAuth Quick Start](../README.md#chatgpt-oauth-quick-start) to configure and run the app with your ChatGPT account. Both walkthroughs use the same local Elasticsearch catalog. This guide covers Release publishing, the isolated Windows runtime, and local verification.

## Prepare the dedicated Elasticsearch instance

The local AICore setup uses Elasticsearch 9.5.4 and a dedicated `aicore-elasticsearch-data` volume. The default host binding is `127.0.0.1:9201` and the cluster is `aicore-cluster`. Use `aicore-elasticsearch` as the container name when it is available. If an existing service on port 9200 owns that name, use the approved name `aicore-elasticsearch-9201` for the dedicated instance on port 9201. Before creating resources, inspect Docker containers, port reservations, and volume ownership. Leave existing Elasticsearch services and their volumes in place. If port 9201 is occupied during a fresh setup, select a free loopback port other than 9200 and use it in both the Docker binding and `Elasticsearch.Endpoint`.

For a fresh instance, enable Elasticsearch security and HTTP TLS. Issue a certificate with the loopback IP in its subject alternative names, mount its PKCS#12 keystore read-only, and publish the dedicated container on the selected loopback port. The current local setup stores the keystore in `Secrets/elasticsearch-http.p12` under the protected data root. Follow the [Elasticsearch HTTPS setup](https://www.elastic.co/docs/deploy-manage/security/set-up-basic-security-plus-https) and [certificate tool reference](https://www.elastic.co/docs/reference/elasticsearch/command-line-tools/certutil).

Use an Elasticsearch API key with cluster `monitor` and index `create_index`, `create_doc`, `read`, `view_index_metadata`, and `monitor` on exactly `iacore-clothing-products-v1`. Store the encoded value as `Elasticsearch.ApiKey` in the external [secrets file](configuration.md#local-data-directory). Set `Elasticsearch.ClusterUuid` and `Elasticsearch.CertificateSha256` in the existing [appsettings.json](../Common/AICore.Configurations/Configurations/appsettings.json) to the verified cluster UUID and server certificate fingerprint, then rebuild. Use the existing volume and certificate when restarting an already provisioned AICore instance.

The [typed seed](../Infrastructure/AICore.Elasticsearch/SeedGenerators/SeedGenerator.cs) runs before the API listens. The default profile seeds the v1 demo. To seed a v2 index, select `Development` or `Benchmark` in `Elasticsearch.CatalogSeedProfile`, or set `Elasticsearch__CatalogSeedProfile` for the API process. Provision the corresponding restricted key first. For verification, read `/`, `/<selected-index>/_mapping`, and `/<selected-index>/_count` with the validated HTTPS client. The v2 mapping includes the generated revision, which startup verifies against the stored documents. [Profiles and credential paths](configuration.md#elasticsearch-clothing-catalog)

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

The API, Benchmark CLI, and MCP use the same protected `LocalData.RootPath`. Configure it before starting these hosts. For the supplied OpenAI connection, set the API key in the local secrets file or its environment override. [Local data directory](configuration.md#local-data-directory) · [Connection settings](configuration.md#active-module-and-model-connection)

## Run with the isolated Windows runtime

This workstation has the Microsoft x64 .NET Runtime and ASP.NET Core Runtime 10.0.16 in `C:\Biztonsági mentések\Projekt\AICore.Data\Runtime\dotnet-10.0.16-win-x64`. Build the solution once with the installed .NET SDK.

```powershell
Set-Location -LiteralPath 'C:\Biztonsági mentések\Projekt\AICore'
& "$env:ProgramFiles\dotnet\dotnet.exe" build .\AICore.sln -c Debug
```

Run the following setup in each PowerShell terminal used to start AICore. The list should include `Microsoft.NETCore.App 10.0.16` and `Microsoft.AspNetCore.App 10.0.16` under the isolated directory. [Microsoft runtime discovery](https://learn.microsoft.com/en-us/dotnet/core/runtime-discovery/troubleshoot-app-launch)

```powershell
Set-Location -LiteralPath 'C:\Biztonsági mentések\Projekt\AICore'
$aicoreDotnet = 'C:\Biztonsági mentések\Projekt\AICore.Data\Runtime\dotnet-10.0.16-win-x64\dotnet.exe'
& $aicoreDotnet --list-runtimes
```

Check that the [dedicated AICore Elasticsearch instance](#prepare-the-dedicated-elasticsearch-instance) is available at `https://127.0.0.1:9201`, then start the API in the first terminal.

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
$env:DOTNET_ROOT_X64 = 'C:\Biztonsági mentések\Projekt\AICore.Data\Runtime\dotnet-10.0.16-win-x64'
& 'C:\Program Files\Microsoft Visual Studio\18\Enterprise\Common7\IDE\devenv.exe' .\AICore.sln
```

Select `AICore.API` as the startup project and use the `AICore.API` project profile. Start the Console after the API responds to health. To debug the Console with F5, keep the API running in its own terminal and select `AICore.Console` as the startup project. When paused in the debugger, check **Debug > Windows > Modules** for `System.Private.CoreLib.dll` under the isolated runtime's `shared\Microsoft.NETCore.App\10.0.16` directory. [Visual Studio Modules window](https://learn.microsoft.com/en-us/visualstudio/debugger/how-to-use-the-modules-window)

## Use the console chat

Enable interactive sessions and make the interactive key available to both processes before opening chat. Choose **New conversation** or open one in **Saved conversations**. The saved list shows the title, state, and last update. It also lets you rename, archive, reopen, or permanently delete a session after confirmation. Archived sessions can be read and must be reopened before sending a prompt. [Session storage and access](configuration.md#session-storage-and-access)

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
| API stops during startup | Check the packaged JSON files and startup output. The API validates its loopback address, module connections, and the dedicated Elasticsearch cluster and seed before listening. |
| Console cannot reach the API or open a session | Check health and confirm both hosts use the same `Api.BaseUrl`, interactive scope, and private local data root. [Session setup](configuration.md#session-storage-and-access) |
| Metadata works but chat fails | Confirm the [dedicated Elasticsearch instance](#prepare-the-dedicated-elasticsearch-instance) is still reachable and check the catalog with a read-only count. For Ollama, check the server and run `ollama list`. For OAuth, stop the API and rerun `--chatgpt-models` as the API's OS user. Follow the [OAuth session guide](ai/llm-providers.md#chatgpt-oauth) if the command reports a sign-in or consent error. Check the [chat error codes](api-reference.md#errors-and-cancellation). |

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
