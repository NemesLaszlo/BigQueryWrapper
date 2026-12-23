# Testing without BigQuery

[goccy/bigquery-emulator](https://github.com/goccy/bigquery-emulator) runs in Docker and needs no Google account:

```bash
docker run -d --name bigquery-emulator -p 127.0.0.1:9050:9050 ghcr.io/goccy/bigquery-emulator:0.8.1 --project=test-project --dataset=test
```

```text
ProjectId=test-project;Location=EU;DefaultDatasetId=test;Endpoint=http://localhost:9050
```

With `Endpoint` set, `CredentialJson` is optional, and anything in it is accepted. **A real credential in a connection
string with an `Endpoint` is used against that address**, so leave it out.

What differs from BigQuery in version 0.8.1:

- no sessions, so no transactions;
- `ExecuteNonQuery` returns -1 for DML, since the emulator reports no row counts;
- DDL ignores the default dataset: write `CREATE TABLE test.orders`;
- array parameters always arrive as `ARRAY<STRING>`.
