# Connecting

## Connection string

```text
ProjectId=my-project;Location=EU;DefaultDatasetId=sales;CredentialJson={"type":"service_account", ...}
```

| Key | Required | Meaning |
|---|---|---|
| `ProjectId` | yes | The Google Cloud project that runs, and pays for, the queries |
| `Location` | yes | Where the data is: `EU`, `US`, `europe-west4`, ... |
| `CredentialJson` | unless `Endpoint` is set | The contents of a service account key file, or of an authorized-user file |
| `DefaultDatasetId` | no | The dataset for table names without one |
| `DefaultDatasetProjectId` | no | The project of that dataset; `ProjectId` when omitted |
| `Timeout` | no | Seconds a command may run, default 120; 0 means no limit |
| `Endpoint` | no | Base URL of an emulator or another BigQuery-compatible service |

Keys ignore case. The first occurrence of a key counts, and unknown keys are ignored. The JSON goes in as it is, line
breaks included. Any other value that contains a `;` needs quotes: `Key="a;b"`.

`BQConnection.ConnectionString` returns the settings **without the credential**, so it can be logged.

## Credentials in code

`BQConnectionInfo` takes any `GoogleCredential`. Without one it uses
[Application Default Credentials](https://cloud.google.com/docs/authentication/application-default-credentials), which
is the best choice on Google Cloud and on a developer machine (`gcloud auth application-default login`): there is no key
to store.

```csharp
await using var connection = new BQConnection(new BQConnectionInfo("my-project", "EU", defaultDatasetId: "sales"));
```

A connection string loads only service account and authorized-user credentials, and never falls back to Application
Default Credentials. Other credential types can start programs or use the identity of the machine, which a setting that
an administrator types into a form should not be able to do.

The account needs the roles *BigQuery Job User* on the project, and *BigQuery Data Viewer* or *Data Editor* on the
datasets.

## Opening, timeouts and cancelling

`Open` does not contact BigQuery, so wrong settings show up with the first command. Run `SELECT 1` to test a connection.

A command that exceeds `CommandTimeout` (by default the connection's `Timeout`), or whose `CancellationToken` is
cancelled, has its job cancelled on the server, so that it stops costing money. A timeout throws `TimeoutException`.

One connection can run several commands at the same time, each with its own `BQCommand`.
