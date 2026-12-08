# Getting Started

Follow the [Ollama Quick Start](../README.md#quick-start) for the shipped local connection or the [OpenAI – ChatGPT OAuth Quick Start](../README.md#chatgpt-oauth-quick-start) to configure and run the app with your ChatGPT account. Both walkthroughs use the same local Elasticsearch catalog. This guide covers Release publishing and local verification.

## Import the clothing catalog

With the [local Elasticsearch endpoint](configuration.md#elasticsearch-clothing-catalog) running, build Release and run the import command from the repository root.

```sh
dotnet Presentation/AICore.API/bin/Release/net10.0/AICore.API.dll --import-clothing-catalog Common/AICore.Configurations/Data/clothing-products.json
```

The command reads the [versioned product array](../Common/AICore.Configurations/Data/clothing-products.json), creates the configured index if needed, verifies the mapping, and creates missing documents in one bulk request. Repeating the command preserves existing documents with the same IDs. The input file stays separate from the packaged runtime settings. A published API accepts the same switch with the path to the catalog file.

Verify the mapping and documents at the default endpoint. A newly populated index has five demo products.

```sh
curl -fsS http://localhost:9200/iacore-clothing-products-v1/_mapping
curl -fsS http://localhost:9200/iacore-clothing-products-v1/_count
curl -fsS 'http://localhost:9200/iacore-clothing-products-v1/_search?filter_path=hits.hits._id'
```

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
| API stops during startup | Check the packaged JSON files and startup output. The API validates its loopback address, active modules, and connection assignments before listening. |
| Console cannot reach the API | Check the health endpoint and confirm both hosts use the same `Api.BaseUrl`. |
| Metadata works but chat fails | Confirm Elasticsearch is reachable and the [catalog import](#import-the-clothing-catalog) succeeded for the configured index. For Ollama, check the server and run `ollama list`. For OAuth, stop the API and rerun `--chatgpt-models` as the API's OS user. Follow the [OAuth session guide](ai/llm-providers.md#chatgpt-oauth) if the command reports a sign-in or consent error. Check the [chat error codes](api-reference.md#errors-and-cancellation). |

## Benchmark the chat path

The [Benchmark CLI and MCP guide](benchmarking.md) covers profile discovery, running the smoke workload, and interpreting results.
