# Benchmarking and MCP

The [Benchmark CLI](../Tools/AICore.Benchmark/) and [MCP host](../Tools/AICore.MCP/) share the same run service. The service checks API health and finds the profile's module in the active-module metadata over REST. It sends that module ID when invoking `Chat` over SignalR with WebSockets. Both transports use the loopback API address with automatic redirects and proxies disabled.

Both hosts load `Api.BaseUrl` from their packaged `Configurations/appsettings.json` through the Benchmark registration. The API alone loads the backend connection files and binds each module to its configured model and the product search to its Elasticsearch index. See the [configuration inventory](configuration.md#file-locations).

## Benchmark CLI

Start the API with the active module and model you intend to measure. From the repository root, list the profiles and run the smoke benchmark.

```sh
dotnet run --project Tools/AICore.Benchmark -- list
dotnet run --project Tools/AICore.Benchmark -- run clothing-smoke --case black-nike-xl
dotnet run --project Tools/AICore.Benchmark -- run clothing-smoke --parallelism 2
```

The CLI prints a run ID when it admits the run. Ctrl+C requests cancellation. Replace `YOUR_RUN_ID` with the UUID from the CLI to inspect a run or resume an eligible run.

```sh
dotnet run --project Tools/AICore.Benchmark -- status YOUR_RUN_ID
dotnet run --project Tools/AICore.Benchmark -- results YOUR_RUN_ID
dotnet run --project Tools/AICore.Benchmark -- resume YOUR_RUN_ID
```

## Profile and dataset

The [`clothing-smoke` profile](../Tools/AICore.Benchmark/Benchmarks/Profiles/clothing-smoke.json) uses the [six-case Hungarian dataset](../Tools/AICore.Benchmark/Benchmarks/Datasets/clothing-search.hu.v1.json). It runs one warmup request and two repetitions per selected case, with one worker by default and a limit of two. It allows five seconds each for metadata and connection setup, 60 seconds per case, and 600 seconds per run. Both entry points load the shipped fixtures from `Benchmarks/Profiles` and `Benchmarks/Datasets` beside the executable.

The Clothing Search evaluator sends smoke prompts through `/extract` and scores the application-owned `matchedIds` array. It leaves malformed or uncertain results unscored. A required condition that the catalog does not support can still yield a verified empty result. Existing results keep their original evaluator revision. The smoke evaluator now records `clothing-search/2`. A module without a registered evaluator still produces operational metrics. [Clothing Search evaluator](../Tools/AICore.Benchmark/Execution/Evaluation/ClothingSearchEvaluator.cs)

The [structured profile](../Tools/AICore.Benchmark/Benchmarks/Profiles/clothing-extraction.json) uses the [fixed extraction dataset](../Tools/AICore.Benchmark/Benchmarks/Datasets/clothing-extraction.hu.v1.json). Each request uses the ClothingSearch application command `/extract <request>` through the same SignalR chat contract. Both profiles measure model extraction and Elasticsearch lookup through the API. Ordinary chat formats the hits as text. Both benchmark profiles use the versioned structured result.

The extraction result separates `conditions`, `matchedIds`, and `issues`. A condition has a kind (`required`, `preferred`, or `excluded`), a field, and a canonical value. The catalog supports product type, brand, audience, color, and size. Category, material, fit, style, and price can be added when catalog data supports them. The model returns search intent and conditions in one response. The application checks each proposed condition against its quoted evidence and the catalog. A validation issue suppresses matching. The catalog applies the accepted conditions and ranks results using preferences.

## MCP server

The MCP host exposes nine tools over local stdio. Protocol messages go to stdout and diagnostics go to stderr. The trusted project registers `aicore_benchmark` and launches `.artifacts/AICore.MCP/AICore.MCP.dll`. Publish to that location. [Codex configuration](../.codex/config.toml)

```sh
dotnet publish Tools/AICore.MCP -c Release -o .artifacts/AICore.MCP
```

Open a new Codex session in the trusted project. Use `list_benchmarks` to verify discovery. The project configuration requests approval before start and resume.

| Tool | Purpose and inputs |
| --- | --- |
| `list_benchmarks` | Lists approved profiles and execution limits. |
| `start_benchmark` | Starts a background run with `profileId` and a new UUID `requestId`. Optional inputs are `caseId` and `parallelism`. Retrying with the same UUID and inputs returns the existing run. |
| `get_benchmark_status` | Reads state and outcome counts by `runId`. |
| `get_benchmark_results` | Reads the report by `runId`, including partial results while active. |
| `cancel_benchmark` | Requests cancellation of a run owned by this host using `runId`. |
| `resume_benchmark` | Resumes an eligible run by `runId` before its first recorded attempt, or recovers reports for a fully recorded run. |
| `get_test_case` | Reads an approved fixture by `datasetId` and `caseId`, optionally pinned to a dataset fingerprint. |
| `get_failed_cases` | Reads a page of failed or unscored attempts and extraction metrics by `runId`, with an optional case filter. |
| `compare_benchmarks` | Compares saved baseline and candidate runs, including field accuracy and case changes. |

Use the returned `runId` to poll status and fetch results. Starting or resuming a run can send dataset prompts to an external provider through the API and incur costs. The open-world tool annotation describes that effect. The profile's target module uses its API-configured connection. The benchmark limits requests to the packaged profile and dataset. On shutdown the host requests cancellation and waits for run finalization.

## Storage and resume

The result directory defaults to `IACore/Benchmark/<run-id>` under the current user's local application data directory. The directory uses the run UUID without hyphens. It contains `summary.json`, `report.md`, and run and checkpoint data. To use another location, set `IACORE_BENCHMARK_DATA_ROOT` to an absolute directory outside any Git checkout. Use the same result root across hosts to read or resume a run. One run at a time can own the result root.

The journal records each attempt before dispatch. A cancelled, interrupted, or storage-failed run can resume before its first recorded attempt. If all attempts are already in the journal, resume can regenerate reports from them, including attempts with an uncertain outcome. A partially recorded run returns `incompatibleRun` when resumed. Its existing checkpoint remains available to status, results, and comparison. The artifacts retain identifiers, outcomes, timings, and scores. Raw prompts and model replies are excluded.

`run.json` is the authoritative run state. Reports are published for the terminal state after both exports have been written. Resume discards the previous exports. If publication fails, the host discards partial exports where the filesystem permits and reports `StorageFailure`. A process interruption or a locked destination may leave a file that belongs to an unfinished publication. Use exports with a matching terminal `run.json`, or read results directly from the CLI or MCP.

## Read and compare results

| Metric | Measurement |
| --- | --- |
| Latency | Successful measured SignalR calls only, excluding warmup and connection setup. Reports include P50, P95, and P99. |
| Throughput | After a run stops and measured time is known, successful, failed, and timed-out measured calls divided by that time. The interval includes worker setup and checkpoint overhead. |
| Accuracy | Correct answers divided by scored responses. |
| Evaluation coverage | Scored responses divided by planned measured calls. |

Structured evaluation compares required, preferred, and excluded fields separately. Field accuracy uses evaluated field slots present in the expectation or response. An invalid extraction with expected fields contributes failed field slots and counts as a failed full structured response. Full structured accuracy and catalog-match accuracy use evaluated attempts as their denominator and are reported separately. Evaluation coverage uses planned attempts, so transport failures are visible even when no response could be evaluated. Structured checkpoint details accompany results from the new profile. Older checkpoints retain their previous scores and have no field details.

The run records a fingerprint of the profile and dataset, the evaluator revision for new runs, and the module, provider, and model IDs reported by the API. Resume checks the profile, dataset, and evaluator and validates the journal against the planned cases and repetitions. When the run dispatches work, it checks the active target through REST and rechecks it after opening each new WebSocket. Advance the evaluator revision when scoring behavior changes. Earlier checkpoints may have an unknown evaluator revision.

Connection ID, effective model settings, and system prompt revision are unavailable through the current API. This prevents resuming a partial run with provably identical conditions. The REST metadata also lacks an identity bound to a particular WebSocket. Qualify comparisons accordingly. Provider-only latency, token counts, and time to first token are unavailable.

The API also omits the clothing index and its data revision from benchmark metadata. The included profiles use the five demo products from the [catalog import](getting-started.md#import-the-clothing-catalog). Keep the same index contents for a baseline and its candidate.

A completed run can include failed, timed-out, or unscored cases. Use the individual outcomes and coverage to interpret the CLI's lifecycle exit status. See the [MCP and Benchmark rules](engineering-guidelines.md#mcp-and-benchmark) for the repository's measurement standards.
