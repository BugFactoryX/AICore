# Getting Started

Follow the [Ollama Quick Start](../README.md#quick-start) for the shipped local connection or the [OpenAI – ChatGPT OAuth Quick Start](../README.md#chatgpt-oauth-quick-start) to configure and run the app with your ChatGPT account. Both walkthroughs use the same local Elasticsearch catalog. This guide covers Release publishing and local verification.

## Prepare the dedicated Elasticsearch instance

The local AICore setup uses an Elasticsearch 9.5.4 container named `aicore-elasticsearch` and a dedicated `aicore-elasticsearch-data` volume. The host binding is `127.0.0.1:9201` and the cluster is `aicore-cluster`. Before creating resources, inspect Docker containers, port reservations, and volume ownership. Leave existing Elasticsearch services and their volumes in place. If port 9201 is occupied, choose a free loopback port other than 9200 and update the AICore endpoint.

For a fresh instance, enable Elasticsearch security and HTTP TLS. Issue a certificate with the loopback IP in its subject alternative names, mount its PKCS#12 keystore read-only, and publish the dedicated container on `127.0.0.1:9201`. The current local setup stores the keystore in `Secrets/elasticsearch-http.p12` under the protected data root. Follow the [Elasticsearch HTTPS setup](https://www.elastic.co/docs/deploy-manage/security/set-up-basic-security-plus-https) and [certificate tool reference](https://www.elastic.co/docs/reference/elasticsearch/command-line-tools/certutil).

Use an Elasticsearch API key with cluster `monitor` and index `create_index`, `create_doc`, `read`, `view_index_metadata`, and `monitor` on exactly `iacore-clothing-products-v1`. Store the encoded value as `Elasticsearch.ApiKey` in the external [secrets file](configuration.md#local-data-directory). Set `Elasticsearch.ClusterUuid` and `Elasticsearch.CertificateSha256` in the existing [appsettings.json](../Common/AICore.Configurations/Configurations/appsettings.json) to the verified cluster UUID and server certificate fingerprint, then rebuild. Use the existing volume and certificate when restarting an already provisioned AICore instance.

The [typed seed](../Infrastructure/AICore.Elasticsearch/SeedGenerators/SeedGenerator.cs) runs before the API listens. For verification, use a client that validates the HTTPS certificate and holds the index-scoped key. Read `/`, `/iacore-clothing-products-v1/_mapping`, and `/iacore-clothing-products-v1/_count` to confirm the cluster identity, mapping, and document count. [Seed behavior and diagnostics](configuration.md#elasticsearch)

## Publish and run

From the repository root, publish the API and console.

```sh
dotnet publish Presentation/AICore.API -c Release
dotnet publish Tools/AICore.Console -c Release
```

The API build and publish outputs include `Modules/ClothingSearch/Prompts/clothing-search.system-prompt.md`. The module reads that path relative to the application base directory at runtime. Check that the prompt is present when deploying only part of the publish output.

From the repository root in one terminal, enter the API publish directory and start the host.

```sh
cd Presentation/AICore.API/bin/Release/net10.0/publish
dotnet AICore.API.dll
```

From the repository root in another terminal, enter the console publish directory and start the client.

```sh
cd Tools/AICore.Console/bin/Release/net10.0/publish
dotnet AICore.Console.dll
```

Each package reads its own `Configurations/` directory. Keep the API and client copies of `Api.BaseUrl` aligned. For source changes to shared runtime settings, use the [configuration inventory](configuration.md#file-locations) and rebuild or republish the affected hosts.

The API, Benchmark CLI, and MCP use the same protected `LocalData.RootPath`. Configure it before starting these hosts. For the supplied OpenAI connection, set the API key in the local secrets file or its environment override. [Local data directory](configuration.md#local-data-directory) · [Connection settings](configuration.md#active-module-and-model-connection)

## Use the console chat

Choose Chat and select an active module when the menu offers more than one. The chat header shows the selected module, provider, and configured model. It also shows the live SignalR status. The console keeps the transcript in memory and sends each message as an individual request to the selected module.

| Keys and commands | Action |
| --- | --- |
| Enter, Left/Right, Home/End | Send the message or move the draft cursor. Enter backend commands such as `/extract` directly. Use `//` to send a Console command name as prompt text. |
| PgUp/PgDn, Shift+PgUp/PgDn, Ctrl+Home/End | Scroll a page or three lines, or jump to the beginning or end of the transcript. |
| F1 or `/help` | Open help. |
| F2 or `/metrics`, F3 or `/details` | View request counts and timings measured in the console, or the latest request details. |
| F4 or `/history`, F5 or `/new` | Open or clear the current in-memory transcript. |
| Esc, F10 or `/exit` | Press Esc to cancel an active request or go back. Use F10 or `/exit` to return to the main menu. |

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
| Console cannot reach the API | Check the health endpoint and confirm both hosts use the same `Api.BaseUrl`. |
| Metadata works but chat fails | Confirm the [dedicated Elasticsearch instance](#prepare-the-dedicated-elasticsearch-instance) is still reachable and check the catalog with a read-only count. For Ollama, check the server and run `ollama list`. For OAuth, stop the API and rerun `--chatgpt-models` as the API's OS user. Follow the [OAuth session guide](ai/llm-providers.md#chatgpt-oauth) if the command reports a sign-in or consent error. Check the [chat error codes](api-reference.md#errors-and-cancellation). |

## Benchmark the chat path

The [Benchmark CLI and MCP guide](benchmarking.md) covers profile discovery, running the smoke workload, and interpreting results.
