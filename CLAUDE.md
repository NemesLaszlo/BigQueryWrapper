# BigQueryWrapper

@AGENTS.md

`AGENTS.md` (imported above) owns the loop, the landing rules and everything about this repo. `REVIEW.md` holds the
review questions. This file holds only what Claude Code needs on top of them.

An ADO.NET provider for Google BigQuery on .NET 10, on top of Google's client library: connections, commands, readers and
transactions that work with Dapper, `DataTable` and code written for other databases. It is one NuGet package, and other
products also use it as a git submodule and keep its connection strings in their settings.

## Where to work

Classes and the project file are in `BigQueryWrapper/`, tests in `BigQueryWrapper.Tests/`. Every path with a folder starts at
the root of the repository.

| If the task touches... | Work in (`BigQueryWrapper/`) | Read first | Proven by (`BigQueryWrapper.Tests/`) |
|---|---|---|---|
| Connection strings and credentials | `BQConnectionInfo.cs`, `ConnectionStringParser.cs` | `docs/connection.md` | `ConnectionInfoTests` |
| Running, waiting for and canceling a job | `BQCommand.cs`, `BQConnection.cs` | `docs/architecture.md`, The life of a query | `CommandTests` |
| Transactions | `BQTransaction.cs`, `BQConnection.cs` | `docs/transactions.md` | `CommandTests`; in `LiveTests` only that BigQuery starts one and rolls it back |
| What a .NET value is sent as | `ParameterTypes.cs`, `BQParameter.cs` | `docs/types.md`, Parameters | `ParameterTests`, `LiveTests` |
| What a column is read as | `ResultTypes.cs`, `BQDataReader.cs` | `docs/types.md`, Reading | `DataReaderTests`, `LiveTests` |
| The emulator | `samples/QuickStart/` | `docs/emulator.md` | CI runs the live tests and the sample against it |
| Checks, the package, releases | `.github/workflows/`, `BigQueryWrapper.csproj` | `AGENTS.md`, Releasing | the checks of the pull request; `release.yml` runs only on a tag |

## Rules

- Run the loop without being asked: `start-work` before the first edit of a code change, `review-code` after the
  last one, `finish-work` before saying anything is done. Say in one line which step you are on.
- Query Microsoft Learn (in `.mcp.json`) or Context7, if you have it, before coding against a library, SDK, CLI tool or
  GitHub action. Google's own docs say
  what BigQuery and its client library do.
- C#: questions about a symbol (callers, implementations, unused code) go to the LSP tool first, if you have it; grep is
  for text in docs, settings and strings.
- Models: agents that plan, investigate or review correctness run on **fable**; agents that build, and the design side
  of reviews, run on **opus**. Never downgrade an agent without asking.
- Builders do the building: a task or a fix goes to its builder agent, unless it is a one-line change.
- Ask questions as a choice of options with a recommendation first, one decision at a time.
- Apply `/unslop` to every commit message, report, plan, doc edit and comment.

## Agents

Each agent ends with project notes: what matters in this repo for its job.

| Agent | Role | Model |
|---|---|---|
| Feature Planner (`feature-planner`) | Plans against the ADO.NET contract, the type mapping and stored connection strings, read-only | fable |
| DeepDive (`deepdive`) | Root causes in jobs, paging, sessions and conversions, read-only | fable |
| Security Vulnerability Scanner (`security-vulnerability-scanner`) | Credentials, connection string input, jobs left running, read-only | fable |
| Clean Code Architect (`clean-code-architect`) | The provider in C#, its tests, the sample, docs | opus |
| DevOps Automator (`devops-automator`) | Workflows, the NuGet package, releases | opus |

## Which skill runs which agent

| Step | Skill | Agents |
|---|---|---|
| Start | `start-work` | `plan-feature` (Feature Planner) drafts, `review-plan` (fresh reviewers) reviews |
| Build | `implement` | Clean Code Architect or DevOps Automator, per task |
| Review | `review-code` | fresh reviewers; fixes by the builder that owns each file |
| Finish | `finish-work` | main context |
| Any | `investigate` | DeepDive |
| Before a release | `security-scan` | Security Vulnerability Scanner |

## Hand-offs between agents

- Bug: DeepDive (`investigate`) → the builder that owns the file, with the handoff as its brief, or `plan-feature`
  when the fix has several tasks → `review-code`.
- Security: Security Scanner (`security-scan`) → the owner's yes for a sensitive area (`REVIEW.md`) →
  the builder that owns each file → `review-code`.
- Release: `security-scan` → DevOps Automator (version, changelog) → the owner merges it and pushes the tag, `release.yml`
  packs, and the owner uploads the package.
- Products that use the library are updated afterwards, in their own repos.
