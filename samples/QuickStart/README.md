# QuickStart

Creates a table, inserts rows with parameters, reads them with ADO.NET, Dapper and a `DataTable`, and drops the table.

Against the [BigQuery emulator](https://github.com/goccy/bigquery-emulator), with no Google account:

```bash
docker run -d --name bigquery-emulator -p 127.0.0.1:9050:9050 ghcr.io/goccy/bigquery-emulator:0.8.1 --project=test-project --dataset=test
dotnet run --project samples/QuickStart
docker rm -f bigquery-emulator
```

Output:

```text
Order 1 by Ada
Order 3 by Ada
Ada: 120.5
Grace: 80
3 rows, 4 columns
```

Against BigQuery, put a connection string into `BQ_CONNECTION_STRING` ([format](../../docs/connection.md)). The sample
creates and drops a table in `DefaultDatasetId`, and the queries are billed to `ProjectId`.
