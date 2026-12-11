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

Open a new Codex session in the trusted project. Use `list_benchmarks` to verify discovery. The project configuration requests approval before start and resume. The MCP host additionally requires `AICORE_MCP_APPROVED_RUN_ID` and `AICORE_MCP_APPROVED_PROFILE` in its process environment. Set them to the operator-approved UUID and profile before launching that host. The six read-only tools remain available without these values. The Benchmark CLI is a separate operator entry point.

| Tool | Purpose and inputs |
| --- | --- |
| `list_benchmarks` | Lists approved profiles and execution limits. |
| `start_benchmark` | Starts a background run with `profileId` and a new UUID `requestId`. Optional inputs are `caseId` and `parallelism`. Retrying with the same UUID and inputs returns the existing run. |
| `get_benchmark_status` | Reads state and outcome counts by `runId`. |
| `get_benchmark_results` | Reads the report by `runId`, including partial results while active. |
| `cancel_benchmark` | Requests cancellation of a run owned by this host using `runId`. |
| `resume_benchmark` | Resumes an eligible run by `runId` after checking its recorded conditions, or recovers reports for a fully recorded run. |
| `get_test_case` | Reads an approved fixture by `datasetId` and `caseId`, optionally pinned to a dataset fingerprint. |
| `get_failed_cases` | Reads a page of failed or unscored attempts and extraction metrics by `runId`, with an optional case filter. |
| `compare_benchmarks` | Compares saved baseline and candidate runs, including field accuracy and case changes. |

Use the returned `runId` to poll status and fetch results. Starting or resuming a run can send dataset prompts to an external provider through the API and incur costs. The open-world tool annotation describes that effect. The profile's target module uses its API-configured connection. The benchmark limits requests to the packaged profile and dataset. On shutdown the host requests cancellation and waits for run finalization.

## Storage and resume

Results live in `Benchmark/<run-id>` under the configured [local data root](configuration.md#local-data-directory). Use the same `LocalData.RootPath` across hosts to read or resume a run. One run at a time can own the result root. The host checks ownership and ACLs on the run directories and files it uses.

The journal records each attempt before dispatch. A cancelled, interrupted, or storage-failed run can resume with missing sequence numbers when its recorded runtime, evaluator, profile, and dataset match. Recorded attempts, including uncertain ones, stay in the journal and are skipped. A legacy partial run without a verified revision remains readable and returns an incompatibility error on resume. A fully recorded run eligible for recovery can regenerate its reports from stored outcomes and scores.

For new publications, the terminal `run.json`, `summary.json`, and `report.md` become visible together in `Benchmark/<run-id>/published/` by a same-volume directory rename. In-progress snapshots and the journal stay in the run directory. Older runs with reports in the run directory remain readable. CLI and MCP results read the committed snapshot and journal.

## Read and compare results

| Metric | Measurement |
| --- | --- |
| Latency | Successful measured SignalR calls only, excluding warmup and connection setup. Reports include P50, P95, and P99. |
| Throughput | After a run stops and measured time is known, successful, failed, and timed-out measured calls divided by that time. The interval includes worker setup and checkpoint overhead. |
| Accuracy | Correct answers divided by scored responses. |
| Evaluation coverage | Scored responses divided by planned measured calls. |

Structured evaluation compares required, preferred, and excluded fields separately. Field accuracy uses evaluated field slots present in the expectation or response. An invalid extraction with expected fields contributes failed field slots and counts as a failed full structured response. Full structured accuracy and catalog-match accuracy use evaluated attempts as their denominator and are reported separately. Evaluation coverage uses planned attempts, so transport failures are visible even when no response could be evaluated. Structured checkpoint details accompany results from the new profile. Older checkpoints retain their previous scores and have no field details.

The run records a fingerprint of the profile and dataset, the evaluator revision, and the API's runtime revision. A new WebSocket and each successful chat response must agree with the recorded target. The runtime revision covers the connection, provider, model, configured generation settings, exact system prompt hash, and concrete catalog index UUID and sequence number. Provider defaults represented by null settings and changes inside the provider are outside the recorded scope.

The current evaluator revisions score the order of the matched IDs. Legacy checkpoints keep their saved scores. Comparisons qualify an intentional prompt-only change or missing legacy runtime metadata. Changes to other measured runtime settings or the catalog mark the runs incompatible. Provider-only latency, token counts, and time to first token are unavailable.

A completed run can include failed, timed-out, or unscored cases. Use the individual outcomes and coverage to interpret the CLI's lifecycle exit status. See the [MCP and Benchmark rules](engineering-guidelines.md#mcp-and-benchmark) for the repository's measurement standards.
