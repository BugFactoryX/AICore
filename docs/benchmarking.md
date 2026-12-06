# Benchmarking and MCP

The [Benchmark CLI](../Tools/IACore.Benchmark/) and [MCP host](../Tools/IACore.MCP/) share the same run service. The service checks API health and active-module metadata over REST and invokes `Chat` over SignalR with WebSockets. Both transports use the loopback API address with automatic redirects and proxies disabled.

## Benchmark CLI

Start the API with the active module and model you intend to measure. From the repository root, list the profiles and run the smoke benchmark.

```sh
dotnet run --project Tools/IACore.Benchmark -- list
dotnet run --project Tools/IACore.Benchmark -- run clothing-smoke --case black-nike-xl
dotnet run --project Tools/IACore.Benchmark -- run clothing-smoke --parallelism 2
```

The CLI prints a run ID when it admits the run. Ctrl+C requests cancellation. Replace `YOUR_RUN_ID` with the UUID from the CLI to inspect a run or resume an eligible run.

```sh
dotnet run --project Tools/IACore.Benchmark -- status YOUR_RUN_ID
dotnet run --project Tools/IACore.Benchmark -- results YOUR_RUN_ID
dotnet run --project Tools/IACore.Benchmark -- resume YOUR_RUN_ID
```

## Profile and dataset

The [`clothing-smoke` profile](../Tools/IACore.Benchmark/Benchmarks/Profiles/clothing-smoke.json) uses the [six-case Hungarian dataset](../Tools/IACore.Benchmark/Benchmarks/Datasets/clothing-search.hu.v1.json). It runs one warmup request and two repetitions per selected case, with one worker by default and a limit of two. It allows five seconds each for metadata and connection setup, 60 seconds per case, and 600 seconds per run. Both entry points load the shipped fixtures from `Benchmarks/Profiles` and `Benchmarks/Datasets` beside the executable.

The [Clothing Search evaluator](../Tools/IACore.Benchmark/Execution/Evaluation/ClothingSearchEvaluator.cs) scores one `TALÁLAT:` line containing a comma-separated set of catalogue IDs or `NINCS` for no match. Missing or ambiguous result lines leave the response unscored and reduce evaluation coverage. A module without a registered evaluator still produces operational metrics.

## MCP server

The MCP host exposes six tools over local stdio. Protocol messages go to stdout and diagnostics go to stderr. Publish the host from the repository root.

```sh
dotnet publish Tools/IACore.MCP -c Release
```

For example, point a local Codex MCP server entry at the published executable on Windows.

```toml
[mcp_servers.iacore_benchmark]
command = 'C:\path\to\IACore.MCP.exe'
enabled_tools = [
  "list_benchmarks", "start_benchmark", "get_benchmark_status",
  "get_benchmark_results", "cancel_benchmark", "resume_benchmark"
]
```

| Tool | Purpose and inputs |
| --- | --- |
| `list_benchmarks` | Lists approved profiles and execution limits. |
| `start_benchmark` | Starts a background run with `profileId` and a new UUID `requestId`. Optional inputs are `caseId` and `parallelism`. Retrying with the same UUID and inputs returns the existing run. |
| `get_benchmark_status` | Reads state and outcome counts by `runId`. |
| `get_benchmark_results` | Reads the report by `runId`, including partial results while active. |
| `cancel_benchmark` | Requests cancellation of a run owned by this host using `runId`. |
| `resume_benchmark` | Resumes an eligible run by `runId`, skipping recorded attempts. |

Use the returned `runId` to poll status and fetch results. Starting or resuming a run can send dataset prompts to an external provider through the API and incur costs. The open-world tool annotation describes that effect. The API's configured active connection controls the provider, and the benchmark limits requests to the packaged profile and dataset. On shutdown the host requests cancellation and waits for run finalization.

## Storage and resume

The result directory defaults to `IACore/Benchmark/<run-id>` under the current user's local application data directory. It contains `summary.json`, `report.md`, and run and checkpoint data. To use another location, set `IACORE_BENCHMARK_DATA_ROOT` to an absolute directory outside any Git checkout. Use the same result root across hosts to read or resume a run. One run at a time can own the result root.

The journal records each attempt before dispatch. Resume skips recorded attempts, including those marked uncertain because the run stopped before an outcome was recorded. Cancelled or interrupted runs can resume. A run with a storage failure can also resume once its checkpoint is readable and writable. The artifacts retain identifiers, outcomes, timings, and scores. Raw prompts and model replies are excluded.

`run.json` is the authoritative run state. Reports are published for the terminal state after both exports have been written. Resume discards the previous exports. If publication fails, the host discards partial exports where the filesystem permits and reports `StorageFailure`. A process interruption or a locked destination may leave a file that belongs to an unfinished publication. Use exports with a matching terminal `run.json`, or read results directly from the CLI or MCP.

## Read and compare results

| Metric | Measurement |
| --- | --- |
| Latency | Successful measured SignalR calls only, excluding warmup and connection setup. Reports include P50, P95, and P99. |
| Throughput | After a run stops and measured time is known, successful, failed, and timed-out measured calls divided by that time. The interval includes worker setup and checkpoint overhead. |
| Accuracy | Correct answers divided by scored responses. |
| Evaluation coverage | Scored responses divided by planned measured calls. |

The run records a fingerprint of the profile and dataset, the evaluator revision for new runs, and the module, provider, and model IDs reported by the API. Resume checks these recorded conditions and validates the journal against the selected cases and repetitions. Each new WebSocket is followed by a fresh REST target check before dispatch. Advance the evaluator revision when scoring behavior changes. Earlier checkpoints may have an unknown evaluator revision.

Connection ID, effective model settings, and system prompt revision are unavailable through the current API. The REST metadata also lacks an identity bound to a particular WebSocket. Qualify comparisons accordingly. Provider-only latency, token counts, and time to first token are unavailable.

A completed run can include failed, timed-out, or unscored cases. Use the individual outcomes and coverage to interpret the CLI's lifecycle exit status. See the [MCP and Benchmark rules](engineering-guidelines.md#mcp-and-benchmark) for the repository's measurement standards.
