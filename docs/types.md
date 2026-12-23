# Types

## Reading

| BigQuery | `GetValue` returns | Also with `GetFieldValue<T>` |
|---|---|---|
| `STRING`, `JSON`, `GEOGRAPHY` | `string` | `Guid` |
| `INT64` | `long` | the other number types |
| `FLOAT64` | `double` | the other number types |
| `NUMERIC`, `BIGNUMERIC` | `decimal` | `BigQueryNumeric`, `BigQueryBigNumeric`, the other number types |
| `BOOL` | `bool` | |
| `BYTES` | `byte[]` | |
| `DATE` | `DateTime` | `DateOnly` |
| `DATETIME` | `DateTime`, kind `Unspecified` | |
| `TIMESTAMP` | `DateTime`, kind `Utc` | `DateTimeOffset` |
| `TIME` | `TimeSpan` | `TimeOnly` |
| `ARRAY<T>` | `T[]` | |
| `STRUCT` | `Dictionary<string, object>` | |
| `INTERVAL`, `RANGE` | `string`, as BigQuery writes it; not inside a `STRUCT` | |

`NULL` is `DBNull.Value`. The typed getters (`GetInt32`, `GetString`, ...) throw `InvalidCastException` for it, so check
`IsDBNull` first or read a nullable type with `GetFieldValue<int?>`.

A .NET `decimal` holds 28 to 29 digits; `NUMERIC` holds 38 and `BIGNUMERIC` 76. Decimal places that do not fit are
dropped, and a number that is too large throws `OverflowException`. `GetFieldValue<BigQueryNumeric>` and
`GetFieldValue<BigQueryBigNumeric>` read every value exactly.

Numbers inside a `STRUCT` keep the types of the Google client library.

`GetDataTypeName` returns the names of the REST API: `INTEGER`, `FLOAT`, `BOOLEAN` and `RECORD` for `INT64`, `FLOAT64`,
`BOOL` and `STRUCT`.

## Parameters

Parameters are named. The `@` belongs in the query and is optional in the parameter's name.

| .NET value | Sent as |
|---|---|
| `string`, `char`, `Guid` | `STRING` |
| integer types, enums | `INT64` |
| `float`, `double` | `FLOAT64` |
| `decimal` | `NUMERIC`, or `BIGNUMERIC` with more than 9 decimal places |
| `bool` | `BOOL` |
| `byte[]` | `BYTES` |
| `DateTime` | `DATETIME` |
| `DateTimeOffset` | `TIMESTAMP` |
| `DateOnly` | `DATE` |
| `TimeOnly`, `TimeSpan` | `TIME` |
| an array or list of these | `ARRAY`, for `IN UNNEST(@ids)` |

Set `DbType` when the value alone does not say enough, which is always the case for `NULL`, or `BigQueryType` for types
that ADO.NET has no name for:

```csharp
command.Parameters.Add(new BQParameter("name", DbType.String, DBNull.Value));
command.Parameters.Add(new BQParameter("payload", BigQueryDbType.Json, "{\"a\":1}"));
```

Three things to know:

- `DateTime` is sent as `DATETIME`, whatever its `Kind`. For a `TIMESTAMP` column use `DateTimeOffset`, or
  `BigQueryDbType.Timestamp` with a UTC or local `DateTime`.
- A `TimeSpan` must be a time of day, from 0:00 to just before 24:00; anything else throws.
- A `double` stays `FLOAT64` even with `DbType.Decimal`, because it may have no exact decimal form.
