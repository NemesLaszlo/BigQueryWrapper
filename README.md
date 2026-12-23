# BigQueryWrapper

![BigQueryWrapper logo](https://raw.githubusercontent.com/NemesLaszlo/BigQueryWrapper/main/assets/icon.png)

**Google BigQuery as an ADO.NET provider for .NET**

[![CI](https://github.com/NemesLaszlo/BigQueryWrapper/actions/workflows/ci.yml/badge.svg)](https://github.com/NemesLaszlo/BigQueryWrapper/actions/workflows/ci.yml)
[![CodeQL](https://github.com/NemesLaszlo/BigQueryWrapper/actions/workflows/codeql.yml/badge.svg)](https://github.com/NemesLaszlo/BigQueryWrapper/actions/workflows/codeql.yml)
[![NuGet](https://img.shields.io/nuget/v/BigQueryWrapper)](https://www.nuget.org/packages/BigQueryWrapper)
[![.NET 10](https://img.shields.io/badge/.NET-10-512bd4)](https://dotnet.microsoft.com/download)
[![License: PolyForm Noncommercial](https://img.shields.io/badge/license-PolyForm%20Noncommercial-blue)](https://github.com/NemesLaszlo/BigQueryWrapper/blob/main/LICENSE)

Google's [.NET client](https://cloud.google.com/dotnet/docs/reference/Google.Cloud.BigQuery.V2/latest) has its own API
for jobs, rows and parameters. BigQueryWrapper puts `DbConnection`, `DbCommand`, `DbDataReader` and `DbTransaction` on
top of it, so BigQuery works with code that already speaks ADO.NET: Dapper, `DataTable`, or your own data layer that
also talks to SQL Server and PostgreSQL.

```csharp
await using var connection = new BQConnection("ProjectId=my-project;Location=EU;DefaultDatasetId=sales;CredentialJson={...}");

await using var command = new BQCommand("SELECT id, customer, amount FROM orders WHERE amount > @minimum", connection);
command.Parameters.AddWithValue("minimum", 100m);

await using var reader = await command.ExecuteReaderAsync();
while (await reader.ReadAsync())
    Console.WriteLine($"{reader.GetInt64(0)}: {reader.GetString(1)}, {reader.GetDecimal(2)}");
```

With [Dapper](https://github.com/DapperLib/Dapper):

```csharp
var orders = await connection.QueryAsync<Order>("SELECT * FROM orders WHERE customer = @customer", new { customer = "Ada" });
```

## What it does

- Named parameters, inferred from the .NET value, arrays included: `WHERE id IN UNNEST(@ids)`
- BigQuery's types read as standard .NET types ([types](https://github.com/NemesLaszlo/BigQueryWrapper/blob/main/docs/types.md))
- Asynchronous calls with cancellation; a timed-out or cancelled command also cancels its job, so it stops costing money
- Large results fetched page by page while you read
- Transactions over several commands ([transactions](https://github.com/NemesLaszlo/BigQueryWrapper/blob/main/docs/transactions.md))
- Service account keys, Application Default Credentials, or an emulator
  ([connecting](https://github.com/NemesLaszlo/BigQueryWrapper/blob/main/docs/connection.md))
- Credentials kept out of `ConnectionString` and error messages

It does not do bulk loading, streaming inserts or table management through the API. Use Google's client for those; both
work side by side.

It is not an Entity Framework Core provider either: EF Core cannot map entities to BigQuery through it. An application
that uses EF Core for its own database can query BigQuery with this library next to it.

## How it works

[![BigQueryWrapper sits between ADO.NET code, Dapper or DataTable and Google's client library, which talks to BigQuery or an emulator](https://raw.githubusercontent.com/NemesLaszlo/BigQueryWrapper/main/docs/diagrams/architecture.png)](https://github.com/NemesLaszlo/BigQueryWrapper/blob/main/docs/architecture.md)

[Architecture](https://github.com/NemesLaszlo/BigQueryWrapper/blob/main/docs/architecture.md) also shows the life of a
query, from the command to the last page.

## Install

It needs .NET 10 or later.

```bash
dotnet add package BigQueryWrapper
```

There are two other ways.

**Git submodule**, to build it with your solution:

```bash
git submodule add https://github.com/NemesLaszlo/BigQueryWrapper.git submodules/BigQueryWrapper
dotnet add YOUR_PROJECT reference submodules/BigQueryWrapper/BigQueryWrapper/BigQueryWrapper.csproj
```

**A file.** Download the `.nupkg` from the [latest release](https://github.com/NemesLaszlo/BigQueryWrapper/releases/latest)
into a folder, and add that folder as a source with `dotnet nuget add source`.

## Try it without a Google account

[samples/QuickStart](https://github.com/NemesLaszlo/BigQueryWrapper/tree/main/samples/QuickStart) runs against the
[BigQuery emulator](https://github.com/NemesLaszlo/BigQueryWrapper/blob/main/docs/emulator.md) in Docker:

```bash
docker run -d --name bigquery-emulator -p 127.0.0.1:9050:9050 ghcr.io/goccy/bigquery-emulator:0.8.1 --project=test-project --dataset=test
dotnet run --project samples/QuickStart
```

## Contributing

See [CONTRIBUTING.md](https://github.com/NemesLaszlo/BigQueryWrapper/blob/main/CONTRIBUTING.md). Report security problems
[privately](https://github.com/NemesLaszlo/BigQueryWrapper/security/advisories/new). Changes are listed in the
[changelog](https://github.com/NemesLaszlo/BigQueryWrapper/blob/main/CHANGELOG.md).

## License

Copyright (c) 2023-2026 László Nemes. The source is available under the
[PolyForm Noncommercial License 1.0.0](https://github.com/NemesLaszlo/BigQueryWrapper/blob/main/LICENSE): you may use,
change and share it for noncommercial purposes, such as personal projects, study, research, and work in schools,
charities and public institutions, as long as you keep the copyright notice.

**Commercial use needs a separate license.** Open an
[issue](https://github.com/NemesLaszlo/BigQueryWrapper/issues) to ask for one.

`.claude/skills/unslop` is third-party material under the MIT License in its folder. It is not part of the package.

BigQuery is a trademark of Google LLC. This project is not affiliated with or endorsed by Google.
