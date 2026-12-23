# Changelog

The format follows [Keep a Changelog](https://keepachangelog.com/en/1.1.0/), and versions follow
[Semantic Versioning](https://semver.org/).

## [Unreleased]

## [1.0.1] - 2026-12-23

### Fixed

- A job that BigQuery reports as finished when it is created is not asked for again, so a failure keeps its message.

### Documentation

- The README says that this is not an Entity Framework Core provider.

## [1.0.0] - 2026-12-23

First public release. The library was used privately before; the notes below are for projects that move from that
version.

### Added

- Asynchronous execution all the way down, with cancellation. A cancelled or timed-out command cancels its job.
- `BYTES`, `JSON`, `GEOGRAPHY`, `BIGNUMERIC`, `ARRAY`, `STRUCT` and `RANGE` columns; `GetFieldValue<T>` for `DateOnly`,
  `TimeOnly`, `DateTimeOffset`, `Guid`, `BigQueryNumeric` and `BigQueryBigNumeric`; `GetValues`.
- `decimal`, `Guid`, `DateOnly`, `TimeOnly`, enum, `DBNull` and array parameters; `BQParameter.BigQueryType`.
- Support for Dapper, `DataTable.Load` and `DbProviderFactory` (`BQProviderFactory`).
- `BQCommand.LastJobId`, `BQParameterCollection.AddWithValue`, quoted values in connection strings.
- A transaction that is disposed without a commit is rolled back.

### Changed

- `NULL` is read as `DBNull.Value` instead of `null`, and the typed getters throw `InvalidCastException` for it.
- `TIME` is read as `TimeSpan` instead of a `DateTime` on the current day, and `INTERVAL` as `string`.
- `RecordsAffected` and `ExecuteNonQuery` return -1 instead of 0 for statements that are not DML.
- `CommandTimeout` is honoured, defaults to the connection's `Timeout`, and rejects negative values. Queries were cut off
  after a minute before.
- `DefaultDatasetId` applies without `DefaultDatasetProjectId` too, in the project of the connection.
- `Endpoint` must be an absolute http or https URL. With an `Endpoint` and no credential, the request carries a
  placeholder token instead of Application Default Credentials.
- `DbType.DateTimeOffset` is sent as `TIMESTAMP`, `DbType.Decimal` as `NUMERIC` (a `double` value stays `FLOAT64`), and
  `DbType.Byte` and the unsigned types as `INT64`.
- An unknown column name or position throws `IndexOutOfRangeException`, and names are matched ignoring case when there
  is no exact match.
- Enumerating a reader yields `DbDataRecord` instead of `BigQueryRow`.
- `Open` throws when the connection has no settings, and `ConnectionString` is then empty instead of throwing.
  `ChangeDatabase` switches the default dataset.
- `ConnectionString` and `ToConnectionString()` leave the credential out.
- `CommandType.StoredProcedure`, `CommandBehavior.SchemaOnly`, output parameters and the isolation levels `Serializable`
  and `Chaos` throw `NotSupportedException` instead of being ignored.
- The constructor of `BQTransaction` is internal; use `BeginTransaction`. Its `IsolationLevel` is always `Snapshot`.

### Fixed

- `FLOAT64` and `NUMERIC` values could not be read on a machine with a decimal comma.
- `TIMESTAMP` values could not be read.
- The timeout was written as 120 into every connection string.
- A command could not be used again after a timeout.
- One HTTP client was created, and never released, per command; it is now one per connection.

[Unreleased]: https://github.com/NemesLaszlo/BigQueryWrapper/compare/v1.0.1...HEAD
[1.0.1]: https://github.com/NemesLaszlo/BigQueryWrapper/compare/v1.0.0...v1.0.1
[1.0.0]: https://github.com/NemesLaszlo/BigQueryWrapper/releases/tag/v1.0.0
