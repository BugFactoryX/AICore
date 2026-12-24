# Benchmarking and MCP

The [Benchmark CLI](../Tools/AICore.Benchmark/) and [MCP host](../Tools/AICore.MCP/) share the same run service. The service checks API health and finds the profile's module in the active-module metadata over REST. It sends that module ID when invoking `Chat` over SignalR with WebSockets. Both transports use the loopback API address with automatic redirects and proxies disabled.

Both hosts default to `http://127.0.0.1:5000`. Set `Api__BaseUrl` for each process that must reach an API on a different loopback port. The API loads the backend model connections and binds search to the exact selected catalog. [Configuration inventory](configuration.md#file-locations)

## Benchmark CLI

From the repository root, list the packaged profiles.

```sh
dotnet run --project Tools/AICore.Benchmark -- list
```

For an approved live smoke run, start the API with the selected model and the Legacy catalog. Follow [MCP-004](engineering-guidelines.md#mcp-usage) for authorization of the target and budget. This command selects one case and one worker.

```sh
dotnet run --project Tools/AICore.Benchmark -- run clothing-smoke --case black-nike-xl --parallelism 1
```

The CLI prints a run ID when it admits the run. Ctrl+C requests cancellation. Replace `YOUR_RUN_ID` with the UUID from the CLI to inspect a run or resume an eligible run.

```sh
dotnet run --project Tools/AICore.Benchmark -- status YOUR_RUN_ID
dotnet run --project Tools/AICore.Benchmark -- results YOUR_RUN_ID
dotnet run --project Tools/AICore.Benchmark -- resume YOUR_RUN_ID
```

## Profile and dataset

The read-only `catalog` command resolves the exact target from the same shipped profile and dataset used at run admission. It prints `Legacy` for the two v1 profiles and `Benchmark` for the two v2 profiles.

```sh
dotnet run --project Tools/AICore.Benchmark -- catalog clothing-search-v2
```

Use the printed value as the API's `--benchmark-catalog` argument. V1 also accepts the default Legacy API. The runner verifies the concrete catalog before dispatching cases and rejects an unknown or mismatched target.

The [`clothing-smoke` profile](../Tools/AICore.Benchmark/Benchmarks/Profiles/clothing-smoke.json) uses the [six-case Hungarian dataset](../Tools/AICore.Benchmark/Benchmarks/Datasets/clothing-search.hu.v1.json). It runs one warmup request and two repetitions per selected case, with one worker by default and a limit of two. It allows five seconds each for metadata and connection setup, 60 seconds per case, and 600 seconds per run. Both entry points load the shipped fixtures from `Benchmarks/Profiles` and `Benchmarks/Datasets` beside the executable.

The smoke evaluator sends prompts through `/extract` and scores the ordered `matchedIds` array. It leaves malformed or uncertain results unscored. A response with empty IDs and only unsupported required-field issues can be scored against the fixture's expected IDs. This records the evaluated outcome for that fixture. To establish a catalog absence, check the exact criteria in the authoritative catalog. The current smoke evaluator revision is `clothing-search/3`. Saved runs retain their recorded evaluator revision and scores. [Clothing Search evaluator](../Tools/AICore.Benchmark/Execution/Evaluation/ClothingSearchEvaluator.cs) · [Outcome attribution](engineering-guidelines.md#ai-and-search-regression-testing)

The [structured profile](../Tools/AICore.Benchmark/Benchmarks/Profiles/clothing-extraction.json) uses the [fixed extraction dataset](../Tools/AICore.Benchmark/Benchmarks/Datasets/clothing-extraction.hu.v1.json). The two v1 profiles exercise the stateless `/extract <request>` command and retain all twelve Legacy fixtures. [Benchmark runner](../Tools/AICore.Benchmark/Execution/BenchmarkRunner.cs)

The structured evaluator compares the versioned response with the extraction fixture. The response carries `conditions`, `matchedIds`, and `issues` separately. [Clothing Search rules and fields](ai/modules.md#clothing-search) · [Structured evaluator](../Tools/AICore.Benchmark/Execution/Evaluation/StructuredExtractionEvaluator.cs)

## V2 profiles and execution plan

Use a dedicated API instance on a separate loopback port. Set `Sessions.Enabled` to `true` and `Sessions.Scope` to `Benchmark` in its packaged settings. Point the Benchmark CLI or MCP host at that API using the same address and private data root. The API initializes a credential for a fresh Benchmark scope and preserves existing scope keys.

Prepare the protected catalog once with the approved credentials and start the API read-only against that catalog.

```sh
dotnet run --project Presentation/AICore.API -- --prepare-catalog Benchmark
dotnet run --project Presentation/AICore.API -- --benchmark-catalog Benchmark
```

Admission checks the concrete index name, global checkpoint, seed fingerprint, and Benchmark session policy before dispatch. [Session storage and access](configuration.md#session-storage-and-access) · [Catalog configuration](configuration.md#elasticsearch-clothing-catalog)

| Profile | Fixed fixtures | Measured turns over two repetitions | Warmup turns | Planned model calls including warmup |
| --- | --- | ---: | ---: | ---: |
| [clothing-search-v2](../Tools/AICore.Benchmark/Benchmarks/Profiles/clothing-search-v2.json) | [40 one-turn searches](../Tools/AICore.Benchmark/Benchmarks/Datasets/clothing-search.hu.v2.json) | 80 | 1 | 81 |
| [session-dialogue-v2](../Tools/AICore.Benchmark/Benchmarks/Profiles/session-dialogue-v2.json) | [12 four-turn conversations](../Tools/AICore.Benchmark/Benchmarks/Datasets/session-dialogue.hu.v2.json) | 96 | 4 | 94 |

Each attempt has its own REST-created session in `Benchmark/Sessions`. Warmup occupies a separate session. The dialogue fixtures include field changes across turns, explicit Sub Histories, reconnection to a saved session, and three `/next` turns per repetition. Reconnection reloads the same session through REST and opens a new SignalR connection. The synthetic restart test also stops and restarts the isolated API on that path. The six measured `/next` turns are excluded from the planned model-call total and checked against the turn ledger.

For a separately authorized Ollama `qwen3:8b` and OpenAI `gpt-6.1-terra` comparison, run each profile once per configured connection with the same catalog, dataset, worker count, and API build. This plans **175 model calls per route** and **350 across both routes**. Record any changed context window, effective output limit, temperature, or tariff. The plan uses one worker by default and supports two. A run that reaches its timeout can yield partial evidence. [Provider routes](ai/llm-providers.md) · [Comparison](#read-and-compare-results)

With the packaged 16,384-token session limit, the local planning ceilings are 1,327,104 tokens for `clothing-search-v2` and 1,540,096 for `session-dialogue-v2` per route. The configured OpenAI tariff and its 4,096-token output cap give upper planning estimates of **USD 2.903040** and **USD 3.368960**. These estimates use the highest configured input rate of USD 1.25 per million tokens and USD 5 per million output tokens. Provider-reported usage determines the measured result. The supplied Ollama route has no configured monetary tariff. [Packaged session model and tariff settings](../Common/AICore.Configurations/Configurations/appsettings.json)

## MCP server

The MCP host exposes nine tools over local stdio. Protocol messages go to stdout and diagnostics go to stderr. The trusted project registers `aicore_benchmark` and launches `.artifacts/AICore.MCP/AICore.MCP.dll`. Publish to that location. On Windows, close Codex sessions using this artifact before republishing so their MCP processes release the assembly files. [Codex configuration](../.codex/config.toml)

```sh
dotnet publish Tools/AICore.MCP -c Release -o .artifacts/AICore.MCP
```

Open a new Codex session in the trusted project. Use `list_benchmarks` to verify discovery. Follow [MCP-004](engineering-guidelines.md#mcp-usage) for approval of live runs. The project configuration prompts before start and resume, and the MCP host checks `AICORE_MCP_APPROVED_RUN_ID` and `AICORE_MCP_APPROVED_PROFILE`. Set them to the approved UUID and profile in the host process environment before launch. The six read-only tools remain available without these values. The Benchmark CLI is a separate operator entry point.

Tool discovery, `list_benchmarks`, and `get_test_case` use the published package. Run operations require the API-initialized or explicitly provisioned [local data root](configuration.md#local-data-directory). If the root is missing or fails the access checks, run operations that reach storage return `StorageFailure`. Set `LocalData__RootPath` before launching Codex when using an alternate data directory.

| Tool | Purpose and inputs |
| --- | --- |
| `list_benchmarks` | Lists approved profiles, execution limits, and planned v2 turns and model calls. |
| `start_benchmark` | Starts a background run with `profileId` and a new UUID `requestId`. Optional inputs are `caseId` and `parallelism`. Retrying with the same UUID and inputs returns the existing run. |
| `get_benchmark_status` | Reads state and outcome counts by `runId`. |
| `get_benchmark_results` | Reads partial or final results by `runId`, including v2 turn, conversation, and usage evidence. |
| `cancel_benchmark` | Requests cancellation of a run owned by this host using `runId`. |
| `resume_benchmark` | Resumes an eligible run by `runId` after checking its recorded conditions, or recovers reports for a fully recorded run. |
| `get_test_case` | Reads an approved fixture by `datasetId` and `caseId`, optionally pinned to a dataset fingerprint. |
| `get_failed_cases` | Reads failed or unscored attempts by `runId`, with faulty turn numbers, typed condition differences, and an optional case filter. |
| `compare_benchmarks` | Compares saved baseline and candidate runs, including field accuracy and case changes. |

Use the returned `runId` to poll status and fetch results. Starting or resuming a run can send dataset prompts to an external provider through the API and incur costs. The open-world tool annotation describes that effect. The profile's target module uses its API-configured connection. The benchmark limits requests to the packaged profile and dataset. On shutdown the host requests cancellation and waits for run finalization.

## Storage and resume

Results live in `Benchmark/<run-id>` under the configured [local data root](configuration.md#local-data-directory). Use the same `LocalData.RootPath` across hosts to read or resume a run. One run at a time can own the result root. The host checks ownership and ACLs on the run directories and files it uses.

The result store creates leases, journals and report files with owner read and write permissions on Unix, independently of a permissive process umask. On both platforms, an existing artifact with weaker permissions is rejected with `StorageFailure`.

The journal records each attempt before dispatch. If the chat invocation loses its response, the attempt is uncertain because the client cannot establish its execution outcome. A cancelled, interrupted, or storage-failed run can resume with missing sequence numbers when its recorded runtime, evaluator, profile, and dataset match. Recorded attempts, including uncertain ones, stay in the journal and are skipped. A legacy partial run without a verified revision remains readable and returns an incompatibility error on resume. A fully recorded run eligible for recovery can regenerate its reports from stored outcomes and scores.

For new publications, the terminal `run.json`, `summary.json`, and `report.md` become visible together in `Benchmark/<run-id>/published/` by a same-volume directory rename. In-progress snapshots and the journal stay in the run directory. Older runs with reports in the run directory remain readable. CLI and MCP results read the committed snapshot and journal.

## Read and compare results

| Metric | Measurement |
| --- | --- |
| Latency | Legacy percentiles cover successful SignalR calls. V2 case percentiles cover the complete conversation including session setup and evidence reads. Each v2 turn also records its SignalR duration. |
| Throughput | Successful, failed, and timed-out measured cases divided by active measurement time. The interval includes worker setup and checkpoint overhead. |
| Accuracy | Correct answers divided by scored responses. |
| Evaluation coverage | Scored responses divided by planned measured calls. |

Structured evaluation compares required, preferred, and excluded fields separately. Field accuracy uses evaluated field slots present in the expectation or response. An invalid extraction with expected fields contributes failed field slots and counts as a failed full structured response. Full structured accuracy and catalog-match accuracy use evaluated attempts as their denominator and are reported separately. Evaluation coverage uses planned attempts, so transport failures are visible even when no response could be evaluated. Structured checkpoint details accompany results from the new profile. Older checkpoints retain their previous scores and have no field details.

The run records fingerprints for the profile and dataset, the evaluator revision, and the API's runtime revision. A new WebSocket and each successful chat response must agree with the recorded target. The runtime revision covers the connection, provider, model, generation settings, effective system prompt SHA-256, and the concrete catalog index UUID and sequence number. Record the build and applicable tool schema or output contract separately under [BENCH-002](engineering-guidelines.md#benchmark-runs). Account for any provider defaults or changes the application cannot observe when comparing runs.

Legacy checkpoints keep their saved scores and comparison rules. The v2 evaluator checks intent, required, preferred and excluded conditions, numeric bounds, exact extraction, product families, variant SKUs, ordering, retained and modified criteria, history isolation, and model-free pagination. Metric-specific rates use applicable evaluated turns. Turn and conversation success rates use the planned sample counts, including missing and unscored measurements. The complete JSON report includes turn results for each measured conversation. [V2 evaluator](../Tools/AICore.Benchmark/Execution/Evaluation/AdvancedClothingEvaluator.cs)

The `clothing-dialogue/2` evaluator counts each applicable expected condition kind and numeric range as incorrect when a recognized non-search response replaces an expected search. It records the missing field and kind pairs. Malformed responses remain unscored. Revision 1 results retain their saved scores. An eligible, fully recorded revision 1 journal can regenerate its reports without dispatching a new attempt. Partial revision 1 runs cannot resume with revision 2.

V2 usage comes from the authenticated turn ledger. Input, output, total, cached input, and reasoning token fields remain unknown when the available provider evidence is incomplete. Context utilization divides reported input tokens by the effective context window. Usage coverage measures calls with provider evidence among observed calls and reports uncertain calls and turns missing ledger evidence. Token and estimated-cost efficiency divide complete known totals by correct turns or successful conversations, respectively. [Session API](api-reference.md#session-rest-endpoints)

V2 comparisons display model, generation settings, context policy, and tariff differences side by side. These changes qualify the comparison. A different catalog, prompt template, dataset, case selection, or evaluator makes the runs incompatible. The report keeps the base prompt and effective turn hashes so an intentional change in remembered criteria can be traced. Resume requires the recorded target and evaluator revisions for any remaining work.

A completed run can include failed, timed-out, or unscored cases. Use the individual outcomes and coverage to interpret the CLI's lifecycle exit status. See the [MCP and Benchmark rules](engineering-guidelines.md#mcp-and-benchmark) for the repository's measurement standards.
