# Contributing

Bug reports and pull requests are welcome. For anything larger than a small fix, open an issue first, so that we agree
on the change before you spend time on it.

## Building and testing

You need the .NET 10 SDK, and Docker for the emulator tests.

```bash
dotnet build
dotnet test
dotnet format --verify-no-changes
```

The tests run against a local fake of the BigQuery REST API. To run the live tests as well, start the emulator and point
the tests to it:

```bash
docker run -d --name bqwrapper-test-emulator -p 127.0.0.1:9050:9050 ghcr.io/goccy/bigquery-emulator:0.8.1 --project=test-project --dataset=test
BQ_TEST_PROJECT=test-project BQ_TEST_ENDPOINT=http://127.0.0.1:9050 dotnet test
```

In PowerShell, set the variables first: `$env:BQ_TEST_PROJECT = 'test-project'`.

## Pull requests

- Add a test that fails without your change.
- Update the docs, and add a line under *Unreleased* in `CHANGELOG.md` when users will notice the change.
- Never commit a service account key, not even a disabled one.
- `AGENTS.md` lists the things that must not change, such as connection string keys. It also describes the Claude Code
  setup the maintainer works with; you do not need it.

## License of contributions

The project is under the [PolyForm Noncommercial License 1.0.0](LICENSE), and the maintainer also grants commercial
licenses. By opening a pull request you confirm that the contribution is yours to give, and you allow the maintainer,
László Nemes, to use and license it under any terms, commercial ones included. You keep the copyright to your work.
