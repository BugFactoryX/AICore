# Getting Started

Use the [Quick Start](../README.md#quick-start) to build the solution and run the first chat from a checkout. This guide covers Release publishing and local verification.

## Import the clothing catalog

With the [local Elasticsearch endpoint](configuration.md#elasticsearch-clothing-catalog) running, build Release and run the import command from the repository root.

```sh
dotnet Presentation/IACore.API/bin/Release/net10.0/IACore.API.dll --import-clothing-catalog Common/IACore.Configurations/Data/clothing-products.json
```

The command reads the [versioned product array](../Common/IACore.Configurations/Data/clothing-products.json), creates the configured index if needed, verifies the mapping, and creates missing documents in one bulk request. Repeating the command preserves existing documents with the same IDs. The input file stays separate from the packaged runtime settings. A published API accepts the same switch with the path to the catalog file.

Verify the mapping and documents at the default endpoint. A newly populated index has five demo products.

```sh
curl -fsS http://localhost:9200/iacore-clothing-products-v1/_mapping
curl -fsS http://localhost:9200/iacore-clothing-products-v1/_count
curl -fsS 'http://localhost:9200/iacore-clothing-products-v1/_search?filter_path=hits.hits._id'
```

## Publish and run

From the repository root, publish the API and console.

```sh
dotnet publish Presentation/IACore.API -c Release
dotnet publish Tools/IACore.Console -c Release
```

Check that the API publish directory contains `Modules/ClothingSearch/Prompts/clothing-search.system-prompt.md` before testing chat. The module reads that file next to the executable at runtime. Release build output includes the prompt. With SDK `11.0.100`, the API publish check reproduced a missing prompt at this path, so use the [build-output Quick Start](../README.md#quick-start) to verify chat if the published prompt is absent.

From the repository root in one terminal, enter the API publish directory and start the host.

```sh
cd Presentation/IACore.API/bin/Release/net10.0/publish
dotnet IACore.API.dll
```

From the repository root in another terminal, enter the console publish directory and start the client.

```sh
cd Tools/IACore.Console/bin/Release/net10.0/publish
dotnet IACore.Console.dll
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
- Active modules should return one entry for `ClothingSearch`, `Ollama`, and `qwen3:8b` when using the supplied configuration.
- OpenAPI should describe the REST endpoints. Use the [example console prompt](../README.md#quick-start) to check the SignalR and model path.

To check localization, set `Localization.DefaultCulture` in the console output copy of `Configurations/appsettings.json` to `en` or `ru` and restart the console. The sample catalogue and system prompt are independent of this setting.

| Symptom | Check |
| --- | --- |
| Build cannot restore packages | Check access to nuget.org. [NuGet.Config](../NuGet.Config) maps the required package families, and [Directory.Packages.props](../Directory.Packages.props) pins their versions through Central Package Management. |
| API stops during startup | Check the packaged JSON files and startup output. The API validates its loopback address, the active module, and the selected connection before listening. |
| Console cannot reach the API | Check the health endpoint and confirm both hosts use the same `Api.BaseUrl`. |
| Metadata works but chat fails | Confirm Elasticsearch is reachable and the [catalog import](#import-the-clothing-catalog) succeeded for the configured index. Verify that Ollama is running and that the configured `ModelId` appears in `ollama list`. Check the [chat error codes](api-reference.md#errors-and-cancellation). |

## Benchmark the chat path

The [Benchmark CLI and MCP guide](benchmarking.md) covers profile discovery, running the smoke workload, and interpreting results.
