# AICore agent instructions

AICore runs task-specific AI modules through an ASP.NET Core API. Dependencies point inward. Domain, Application, and Sessions own business decisions. Infrastructure owns provider details. The API composition root wires adapters through typed contracts. [Project map](docs/architecture.md#project-dependencies) · [Configuration](docs/configuration.md#file-locations) · [Build and setup](README.md#quick-start)

## Rule precedence

1. Execution environment permissions and implemented checks.
2. Repository [HARD rules](#hard-rules) and [STOP_REQUIRED](#stop_required).
3. Approved architecture, dependency boundaries, and public contracts.
4. Mandatory Engineering Guidelines.
5. Applicable directory instructions.
6. Task requirements within the authorized scope.
7. Nonbinding preferences.

Apply compatible rules together. Use the governing rule's approval process for exceptions.

## Task routing

Identify affected paths and read applicable `AGENTS.md` files from the root to each path. Use [GOV] to select LIGHT, STANDARD, or STRICT by impact. Apply [verification] to the whole change and load the relevant rules below.

| Task | Required reading |
| --- | --- |
| C# implementation | [METHOD], [TYPE], [USING], [NULL], [ASYNC], [COLL] |
| Architecture, contracts, or structure | [ARCH], [STRUCT], [DTO], [MAP], [REF] |
| Configuration | [CONFIG], [SEC], [REF] |
| AI, LLM providers, prompts, or tool calling | [AI], [CLIENT], [ASYNC], [DTO], [MAP], [SEC], [AI testing] |
| Elasticsearch or catalog | [ELASTIC], [SEARCH], [CONFIG], [CLIENT], [ASYNC], [SEC] |
| Persistence | [ARCH], [DB], [SEC], [ASYNC] |
| MCP or benchmark | [MCP], [BENCH], and applicable rules for contracts, fixtures, and side effects |
| Code review | [verification] and every affected rule group, including applicable `COLL-007` and `TYPE-008` checklists |
| Documentation | [GOV], [REF], and the rules the documentation describes |

For prompt or extraction evidence, follow [MCP usage] for saved runs and live-run approval.

## HARD rules

- Start from the source, project references, configuration loaders, and relevant tests. Reuse existing components and keep the smallest coherent change in the owning layer. Preserve approved behavior and public contracts unless the developer authorizes a change. [ARCH]
- Check existing files, ownership, and loaders before changing configuration. Create configuration files only when the developer requests creation at the exact path or explicitly approves that path. [CONFIG]
- Stay within authorized repositories, data, and environments. Follow the [security][SEC] rules, the [protected DataAccess and stored procedure rules][DB], and the prior approval gate for [SEARCH-008][SEARCH].
- Inspect the working tree and index before editing. Preserve staged and unstaged work and keep the diff focused. Stage, commit, or use `git reset`, `git restore`, `git clean`, or `git revert` only with explicit permission.
- Update the existing canonical documentation affected by the change and report the checks actually run. [verification]

## Build and completion

Run the applicable checks from the repository root with the .NET 10 SDK. The [solution workflow](.github/workflows/validate.yml) runs the Release checks on Windows and Linux.

```powershell
dotnet restore AICore.sln
dotnet build AICore.sln -c Release --no-restore
dotnet test AICore.sln -c Release --no-build --no-restore
dotnet format AICore.sln --verify-no-changes --no-restore
git diff --check
```

Use [verification] to check affected behavior, untracked files, references and documentation. Record actual results, unresolved risks and approvals. Submit STRICT changes for independent review and developer sign-off under [GOV].

## STOP_REQUIRED

Pause the affected action when:

- A requirement, rule conflict, missing prerequisite, or material business or architectural decision prevents safe execution.
- A required configuration path lacks approval, the action exceeds authorized scope, or the change would cross an architectural boundary or change a critical contract without approval.
- Existing user work could be lost, a restricted Git action lacks permission, or a protected resource is required.
- The action involves production credentials or an irreversible operation without explicit developer authorization.
- [SEARCH-008][SEARCH] requires prior approval.

Use the [structured STOP_REQUIRED report](docs/engineering-guidelines.md#stop_required-report). Continue independent authorized work.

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
[SEARCH]: docs/engineering-guidelines.md#search-008-change-control
[DB]: docs/engineering-guidelines.md#protected-data-access
[AI]: docs/engineering-guidelines.md#ai-engineering-governance
[AI testing]: docs/engineering-guidelines.md#ai-and-search-regression-testing
[MCP]: docs/engineering-guidelines.md#mcp-tools
[BENCH]: docs/engineering-guidelines.md#benchmark-runs
[MCP usage]: docs/engineering-guidelines.md#mcp-usage
[verification]: docs/engineering-guidelines.md#verification-and-review
