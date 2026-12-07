# AICore agent instructions

AICore orchestrates task-specific AI modules through a shared ASP.NET Core API. Keep dependencies inward, business decisions in Domain or Application, provider details in Infrastructure, and communication across layers on typed contracts. The API composition root wires the adapters. Use the [project map](docs/architecture.md#project-dependencies), [configuration inventory](docs/configuration.md#file-locations), and [README](README.md) to locate owners and commands.

## Rule precedence

Apply the following order within the repository, subject to the permissions and instructions of the execution environment.

1. Technically enforced constraints, including permissions and implemented checks.
2. Repository [HARD rules](#hard-rules) and [STOP_REQUIRED](#stop_required).
3. Approved architecture, dependency boundaries, and public contracts.
4. Mandatory engineering rules in the [Engineering Guidelines](docs/engineering-guidelines.md).
5. Applicable local module or directory instructions.
6. Task-specific requirements within the authorized scope.
7. Nonbinding development preferences.

Apply compatible requirements together. Follow applicable directory instructions. Local instructions and task requirements can add constraints. An exception requires the authorization specified by the governing rule. Use [STOP_REQUIRED](#stop_required) for unresolved conflicts.

## Task routing

Read this file first. Before changing or reviewing anything, identify the affected components, read the applicable sections below, and follow references that apply to the change. Apply [GOV] and the [verification requirements][verification] throughout. Include cross-cutting architecture, security, and contract rules whenever the task affects those boundaries. A task may need multiple rows.

| Task | Required reading |
| --- | --- |
| C# implementation | [METHOD], [TYPE], [USING], [NULL], [ASYNC], [COLL] |
| Architecture | [ARCH], [STRUCT], [DTO], [MAP], [REF] |
| Configuration | [CONFIG], [SEC], [REF] |
| LLM provider | [CLIENT], [ASYNC], [DTO], [MAP], [SEC] |
| Elasticsearch or catalog | [ELASTIC], [CONFIG], [CLIENT], [ASYNC], [SEC] |
| MCP | [MCP], [BENCH] when the tool exposes benchmark behavior, and the rules for affected contracts, fixtures, and side effects |
| Benchmark | [BENCH], [MCP] when the change affects the tool surface, and the rules for affected execution, contracts, fixtures, and data |
| Structural refactoring or renaming | [STRUCT], [ARCH], [REF] |
| Code review | [Verification and review][verification] and every rule group affected by the change, including the applicable `COLL-007` and `TYPE-008` checklists |
| Documentation | [GOV], [REF], and the technical rules the documentation describes |

For discard assignments, explicit side effects, and variable use in C# implementation and review, see [METHOD-009 and METHOD-010][METHOD] and [TYPE-009][TYPE].

For prompt optimization and extraction regressions, use the available AICore MCP benchmark tools under [MCP usage](docs/engineering-guidelines.md#mcp-usage). Reuse saved evidence for read-only work and obtain approval before live runs.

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

[GOV]: docs/engineering-guidelines.md#development-governance
[METHOD]: docs/engineering-guidelines.md#c-coding-standards
[TYPE]: docs/engineering-guidelines.md#strong-typing--magic-values
[USING]: docs/engineering-guidelines.md#global-usings
[NULL]: docs/engineering-guidelines.md#nullable-and-default-values
[ASYNC]: docs/engineering-guidelines.md#async--cancellation-management
[COLL]: docs/engineering-guidelines.md#collection-management--code-simplicity
[ARCH]: docs/engineering-guidelines.md#clean-architecture
[STRUCT]: docs/engineering-guidelines.md#project-structure--folder-organization
[DTO]: docs/engineering-guidelines.md#data-contracts
[MAP]: docs/engineering-guidelines.md#mapping
[REF]: docs/engineering-guidelines.md#structural-changes--reference-integrity
[CONFIG]: docs/engineering-guidelines.md#configuration-hard-rules
[SEC]: docs/engineering-guidelines.md#security-credentials--ai-data-governance
[CLIENT]: docs/engineering-guidelines.md#external-clients
[ELASTIC]: docs/engineering-guidelines.md#elasticsearch
[MCP]: docs/engineering-guidelines.md#mcp-tools
[BENCH]: docs/engineering-guidelines.md#benchmark-runs
[verification]: docs/engineering-guidelines.md#verification-and-review
