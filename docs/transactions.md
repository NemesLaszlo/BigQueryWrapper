# Transactions

```csharp
await using var transaction = (BQTransaction)await connection.BeginTransactionAsync();

await using var update = new BQCommand("UPDATE accounts SET balance = balance - @amount WHERE id = @id", connection, transaction);
update.Parameters.AddWithValue("amount", 100m);
update.Parameters.AddWithValue("id", 1);
await update.ExecuteNonQueryAsync();

await transaction.CommitAsync();
```

A transaction that is disposed without a commit is rolled back.

- BigQuery ties the statements together with a [session](https://cloud.google.com/bigquery/docs/sessions-intro), which
  the library creates. Starting a transaction therefore takes two extra jobs, and each statement is a job of its own.
  For a few statements that belong together, one script with `BEGIN TRANSACTION; ... COMMIT TRANSACTION;` is faster.
- The isolation level is always snapshot. Asking for `Serializable` or `Chaos` throws `NotSupportedException`.
- Two transactions that change the same table conflict: BigQuery aborts one of them with a `GoogleApiException` whose
  message contains *Transaction is aborted due to concurrent update*. Run that transaction again.
- DDL is allowed on temporary tables only.
- The automated tests run transactions against a local stand-in for BigQuery, because the emulator has no sessions. Try
  yours against a test dataset first, and please report what does not work.
- The library does not end the session after the commit; BigQuery closes it after 24 hours without activity.
