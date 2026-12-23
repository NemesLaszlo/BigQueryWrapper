# Review

What every review of a change checks, whoever does it. Each point is a yes-or-no question. A "no" blocks the change,
unless the owner accepts it with the reason recorded.

## Always

1. **Checks.** Do the build (no warnings), the tests and the format check pass, with the counts recorded? For what only
   BigQuery itself can show, does the report say it was not run?
2. **The plan.** Does the change do what its plan or issue says, all of it and only that?
3. **Invariants.** Does it leave the hard invariants in `AGENTS.md` alone, or name the owner's decision?
4. **Tests.** Is new behaviour covered by a test that fails without it, and a bug fix by one that reproduced the bug?
5. **Secrets.** No keys, tokens or connection strings with credentials anywhere, exception messages included?
6. **Docs.** Did the XML comments, `README.md`, `docs/`, the sample and `CHANGELOG.md` move with it?
7. **Dependencies.** Is each new or bumped package needed, free of known advisories, and under a licence that allows
   distribution with a PolyForm Noncommercial library?
8. **Evidence.** Does every claim in the report point at a test, a capture or a measured number?

## Sensitive areas

On top of those in `.claude/skills/review-code/lenses.md`:

- **Credentials:** `BQConnectionInfo`, `ConnectionStringParser`, and anything that formats an exception near them.
- **Value conversion:** `ParameterTypes`, `ResultTypes`, `BQDataReader`. A wrong value is worse than an exception.
- **Release:** `.github/workflows/`, `Directory.Build.props`, `LICENSE`.

A finding here is never fixed without the owner's yes, and a blocker here is never waived.

## Project lenses

`(correctness)` runs on fable, `(design)` on opus.

### value-fidelity (correctness)

Applies when: a type mapping, a conversion or the reader is in the scope. Applies to plans: yes.

Follow one value of each affected type both ways. Does it survive the extremes (long.MinValue, 38-digit NUMERIC,
microseconds, year 1), another culture (decimal comma), another time zone, NULL and an empty array? Is anything rounded,
truncated or reinterpreted without the docs saying so? A silent change is a blocker.

### ado-net-contract (correctness)

Applies when: a class that derives from a `System.Data.Common` type is in the scope. Applies to plans: yes.

Does each override do what the base class documents: `DBNull.Value` for NULL, `IndexOutOfRangeException` for an unknown
column, -1 affected rows for a query, an implicit rollback when a transaction is disposed? Do Dapper and
`DataTable.Load` still work? Does the async path stay async, and does the sync one share its logic?

### job-lifecycle (correctness)

Applies when: `BQCommand`, `BQConnection` or `BQTransaction` is in the scope. Applies to plans: yes.

A BigQuery job costs money until it ends. On a timeout, a cancelled token or an exception, is the job cancelled, and can
the command run again? Is a session's transaction rolled back? Is the HTTP client released, and not while a reader still
fetches pages?
