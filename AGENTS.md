# Agent workflow

How work happens in this repository, for any person or coding agent. Claude Code imports this file from `CLAUDE.md`.
The setup is [claude-code-harness](https://github.com/NemesLaszlo/claude-code-harness), cut down to what a single .NET
library needs. Contributors do not have to use it; `CONTRIBUTING.md` is enough for a pull request.

## The loop

| Step | Skill | What happens |
|---|---|---|
| Start | `start-work` | Reads the repo's state and sizes the change. Small: build it. Otherwise `plan-feature` drafts `_Plans/<topic>-YYYY-MM/PLAN.md`, `review-plan` reviews it, the owner approves. No code before that. |
| Build | `implement`, or directly for a small change | One builder agent per task, each with its test. |
| Review | `review-code` | Scope resolved with git, depth by size and risk, every finding refuted with quoted evidence, fixes re-reviewed until clean. |
| Finish | `finish-work` | Docs moved, checks with their numbers, a report with proposed commit messages. |

Also: `investigate` (root cause before fixing a bug you do not understand), `security-scan` (before a release),
`unslop` (every text a person will read).

A change is **small** when it touches a few files and none of the public API, the type mapping, credentials or the
workflows. Anything else gets a plan.

## How a change lands

- Nothing is committed or pushed unless the owner asks. Never stash, reset, clean or check out over uncommitted work.
- Contributors open a pull request against `main`; the checks in `ci.yml` and `codeql.yml` must pass.
- A commit holds one coherent change with its tests and docs, staged by name. The subject says what changed, in the
  imperative; the body says why. No plan or finding ids, no AI co-author trailers or "Generated with" lines.
- Never force-push `main`.

## Plans and evidence

Plans (`_Plans/`) and review packs (`.local/`) are git-ignored: they stay on the machine. A claim that something works
points at its proof: a test that fails without the change, a request and response pair, or a measured number. Say
plainly what was not verified, above all what only the emulator, and not BigQuery itself, has run.

## Models

Agents that plan, investigate or review correctness run on **fable**; agents that build, and the design side of
reviews, run on **opus**. A review's serious findings are refuted by the model that did not find them. When fable is
not available, name opus for the run and record that the second opinion was lost.

## Working together

- Uncommitted changes that are not yours belong to someone: never overwrite, stage or revert them; ask.
- One build or test run at a time: parallel `dotnet` runs collide on `bin` and `obj`. Review agents read, never build.

## Never

- Write code for a plan-size change before the plan is approved, or call work done before `review-code` is clean.
- Read or print secrets. Never put a key or a real connection string in code, a test, a sample, a doc or a commit.
- Weaken a test, an analyzer, a warning setting or a review step to make a change pass.
- Change an invariant below without the owner's decision recorded.

## This repository

### Layout

| Path | What |
|---|---|
| `BigQueryWrapper/` | The library, one package, namespace `BigQueryWrapper` |
| `BigQueryWrapper.Tests/` | NUnit tests: against `FakeBigQuery` (a local REST endpoint), and `LiveTests` against an emulator or BigQuery |
| `samples/QuickStart/` | A console program that runs against the emulator; CI runs it |
| `docs/` | Guides linked from `README.md` |
| `assets/` | Logo sources and the package icon |

### Commands and checks

```bash
dotnet build -c Release                       # 0 warnings; CI treats them as errors
dotnet test -c Release                        # live tests are skipped without BQ_TEST_PROJECT
dotnet format --verify-no-changes
```

Live tests against the emulator:

```bash
docker run -d --name bqwrapper-test-emulator -p 127.0.0.1:9050:9050 ghcr.io/goccy/bigquery-emulator:0.8.1 --project=test-project --dataset=test
BQ_TEST_PROJECT=test-project BQ_TEST_ENDPOINT=http://127.0.0.1:9050 dotnet test -c Release
```

`LiveTests.cs` lists the variables for a run against BigQuery itself. Only that run covers transactions, because the
emulator has no sessions.

### Code

- The async method holds the logic and the sync one waits for it. Every `await` in the library has `ConfigureAwait(false)`.
- Public classes are named `BQ...`, and all but `BQConnectionInfo` derive from their `System.Data.Common` base class. Helpers
  are `internal`.
- File-scoped namespaces, and an XML comment on every public member of the library: a warning of the build, an error in CI.
  `_field` for private fields of an instance, and lines up to about 140 characters; nothing checks these two.
- Versions of dependencies are in `Directory.Packages.props` only. The library itself has one dependency, Google's client.

### Environment and tests

- Any .NET 10 SDK (`global.json` takes the newest feature band). `dotnet test` needs nothing else: `FakeBigQuery` answers on
  localhost with what a test prepared, and records what it was sent.
- The live tests against the emulator need Docker; remove `bqwrapper-test-emulator` afterwards.
- The emulator accepts any credential and has no sessions. Sign-in, transactions, affected
  rows, arrays other than of strings, and costs are shown by BigQuery itself only:
  a run there costs money and needs the owner's yes.

### Hard invariants and one-way doors

- The project path `BigQueryWrapper/BigQueryWrapper.csproj` and the namespace stay: projects reference them through a
  git submodule.
- Connection strings are stored in other products' settings. A string that worked keeps working: keys are added, never
  renamed or made required, and unknown keys are ignored.
- The two `Required property 'CredentialJson' ...` messages are quoted in another product's documentation; their text
  stays.
- `GoogleApiException` from BigQuery reaches the caller unwrapped: callers decide on retries from its `Error.Errors`.
- The credential never appears in `ConnectionString`, `ToConnectionString()` or an exception.
- Only `service_account` and `authorized_user` credentials load from a connection string. Other types can run local
  programs or use the host's identity, so they are available in code only, through `BQConnectionInfo.Credential`.
- `net10.0` is the only target until the owner decides otherwise.
- Changing what a column is read as, or a value is sent as, is a breaking change: a major version and a changelog line.

### Releasing

Set `<Version>` in `BigQueryWrapper/BigQueryWrapper.csproj`, move the Unreleased lines in `CHANGELOG.md` under the new
version, commit, then push the tag `v<version>`. `release.yml` runs the checks
of `ci.yml`, packs, and creates the GitHub release with the `.nupkg` attached. A tag is the owner's to push.

The owner then downloads the `.nupkg` from the release and uploads it at <https://www.nuget.org/packages/manage/upload>.
A version on nuget.org can be hidden but never deleted or replaced.
