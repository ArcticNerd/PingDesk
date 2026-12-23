# PingDesk engineering

Start with [architecture](docs/architecture.md), [decisions](docs/decisions.md) and
the [prioritized backlog](docs/roadmap.md). Check the current checkout, project
version and schema, local guidance, tests, staged and unstaged edits, untracked
source and active worktrees. Use the current source as the baseline. A release
tag may have different data semantics.

## Responsibilities

The lead architect owns priorities, interfaces, integration and acceptance.
Activate only the roles needed for each task. Use the strongest available model
with high reasoning for the lead, QA and reliability review. Use a standard
coding model with medium reasoning for implementation and low or medium for docs.

| Role | Scope | Required evidence |
| --- | --- | --- |
| Backend Engineer | Scheduling, ICMP, DNS, SQLite, performance | Reproduction, code delta, data and timing assertions |
| Frontend Engineer | Dashboard, history, accessibility, exports | UI or API fixtures for affected states, layouts and downloads |
| QA Engineer | Regressions, edge cases, integration | Independent reproduction, commands and results for the candidate |
| Security and Reliability Engineer | Access, recovery, data integrity, resource limits | Failure scenarios, severity, verification and residual risks |
| Documentation and Release Engineer | Guides, upgrades, compatibility, packages | Checked references, platform matrix and explicit test gaps |

## Working agreement

- Give each contributor a file scope, acceptance criteria, deliverables and test
  constraints. Use separate branches or worktrees for independent implementation.
  Reproduce relevant local edits there without committing user work. Recheck
  source hashes before applying reviewed deltas to a dirty checkout.
- Parallelize independent work. Sequence dependent changes. Keep changes small
  and compatible. Ask the product owner about breaking changes, consequential
  architecture choices and ambiguous product behavior.
- Use synthetic targets and disposable databases. Packaged smoke runs use
  loopback. Keep credentials, private network details and production data out
  of fixtures, output and commits. Production probing needs authorization.
- Reproduce a defect before fixing it. Run the affected tests and get independent
  QA or reviewer sign-off before integration. Record commands, platform, failures
  and unverified cases. Update the roadmap and decisions when behavior changes.
- Never push, publish or deploy without explicit product-owner approval. Keep
  service installation and upgrade tests on disposable authorized machines.

## Checks from the repository root

Use the .NET 10 SDK. Run `dotnet restore qa/Storage.csproj --locked-mode`
then `dotnet run --project qa/Storage.csproj --no-restore`. Run
`dotnet restore src/PingDesk.csproj --locked-mode` and
`dotnet build src/PingDesk.csproj -c Release --no-restore` for server changes.
For packaging, follow [Development](README.md#development). Build with
`./Build.ps1` in PowerShell 7.4+ and run `python qa/smoke.py <archive>` with
Python 3.12+ on the matching OS. Keep existing distribution artifacts separate.
Cross-compilation alone does not validate service installation or rollback.
