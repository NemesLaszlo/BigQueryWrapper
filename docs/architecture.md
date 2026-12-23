# Architecture

![BigQueryWrapper sits between ADO.NET code, Dapper or DataTable and Google's client library, which talks to BigQuery or an emulator](diagrams/architecture.png)

Each public class derives from its ADO.NET base class, so existing tools work with it. Authentication, serialization and
HTTP are left to Google's client library. A connection builds one client with the first command and releases it when the
connection is disposed.

| Class | Base class | Does |
|---|---|---|
| `BQConnection` | `DbConnection` | Holds the settings (`BQConnectionInfo`) and the client |
| `BQCommand` | `DbCommand` | Runs a statement as a BigQuery job, waits for it, cancels it |
| `BQDataReader` | `DbDataReader` | Reads the rows and fetches further pages |
| `BQParameter`, `BQParameterCollection` | `DbParameter`, `DbParameterCollection` | Named parameters |
| `BQTransaction` | `DbTransaction` | Keeps a BigQuery session, commits or rolls back |
| `BQProviderFactory` | `DbProviderFactory` | Creates the others for provider-independent code |

## The life of a query

![A command creates a job, polls until it is done, and returns a reader that fetches pages; on a timeout or cancellation the job is cancelled](diagrams/query.png)

The synchronous methods run the same code as the asynchronous ones and block until it is done.

The diagrams are made with [draw.io](https://www.drawio.com). Edit the `.drawio` file, then export it as PNG at 200%
with a border of 10.
