# AICore.Benchmark instructions

Apply the [root instructions](../../AGENTS.md) for all changes in this project.

- Changes to the shared run service or its result contracts affect the CLI and the MCP adapter. Trace both entry points using the [benchmark guide](../../docs/benchmarking.md).
- For fixture or evaluator changes, check saved scores and the compatibility conditions for comparison and resume. Keep the evaluator revision aligned with scoring semantics. Apply [Benchmark rules](../../docs/engineering-guidelines.md#benchmark-runs) and [MCP usage](../../docs/engineering-guidelines.md#mcp-usage).
