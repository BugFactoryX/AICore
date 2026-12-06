# IACore agent instructions

These rules apply throughout the repository. Read the [Engineering Guidelines](docs/engineering-guidelines.md) before editing. Use the [project map](docs/architecture.md#project-dependencies) and [configuration inventory](docs/configuration.md#file-locations) to locate owners, and the [README](README.md) for build and run commands. Follow applicable directory instructions. They may add local requirements and must preserve the repository-wide HARD rules.

For changes to the MCP host, benchmark runners, or their public contracts and fixtures, apply the [MCP and Benchmark rules](docs/engineering-guidelines.md#mcp-and-benchmark).

For prompt optimization and extraction regressions, use the available IACore MCP benchmark tools and follow [MCP usage](docs/engineering-guidelines.md#mcp-usage). Reuse saved evidence for read-only work and obtain approval before live runs.

For project layout and folder decisions, apply the [Project Structure & Folder Organization rules](docs/engineering-guidelines.md#project-structure--folder-organization).

For C# implementation and review, apply the [Async & Cancellation rules](docs/engineering-guidelines.md#async--cancellation-management) and [GlobalUsings rules](docs/engineering-guidelines.md#global-usings), including their approval and verification requirements.

For collection changes and reviews anywhere in the repository, apply the [Collection Management & Code Simplicity rules](docs/engineering-guidelines.md#collection-management--code-simplicity), including the `COLL-007` review checklist.

For C# implementation and review, apply the [Strong Typing & Magic Values rules](docs/engineering-guidelines.md#strong-typing--magic-values), including the `TYPE-008` review checklist.

Apply the [Options rules](docs/engineering-guidelines.md#configuration-hard-rules) to JSON configuration models and [ELASTIC-001](docs/engineering-guidelines.md#elasticsearch) to catalog and index changes.

## HARD rules

- Start with the source code, project references, configuration loaders, and relevant tests. Reuse the existing implementation and make the smallest change that satisfies the request. Keep changes in the owning layer and preserve existing behavior and public contracts unless the developer authorizes a change. See [Architecture and dependency injection](docs/engineering-guidelines.md#architecture-and-dependency-injection).
- Before changing configuration, check the existing files, owning project, and loader. Create a configuration file only when the developer explicitly requests it and specifies its path, or explicitly approves the exact path proposed by the agent. Follow the [CONFIG rules](docs/engineering-guidelines.md#configuration-hard-rules) for ownership, approval details, and security.
- Access repositories, data, and environments only within the authorized scope. Apply the [security rules](docs/engineering-guidelines.md#security-credentials--ai-data-governance) to credentials and private data.
- Inspect the working tree and index before editing. Keep the diff focused on the task. Avoid unnecessary comments, unrelated formatting, and automatic repository-wide refactors. Preserve existing staged and unstaged work.
- Stage or commit only with explicit permission. `git reset`, `git restore`, `git clean`, and `git revert` require explicit permission. Keep Git operations and review decisions under developer control.
- Update the relevant canonical documentation when an authorized change affects it. Apply the [Engineering Guidelines](docs/engineering-guidelines.md#verification-and-review) to verification, review, and the final change report.

## STOP_REQUIRED

Pause the affected action and request a developer decision when:

- The necessary change is unclear, including an instruction conflict that cannot be resolved from the task and source.
- A required new configuration file lacks approval for its exact path.
- Existing user work could be lost, or the task requires a Git action listed above without explicit permission.
- The action would violate an architectural boundary or require an unauthorized critical contract change.
- The action involves production credentials or an irreversible operation. Obtain explicit developer authorization before proceeding with such an action.

State which action is blocked and why. Continue independent work within the approved scope.
