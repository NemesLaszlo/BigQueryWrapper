using System.Data;
using BigQueryWrapper;
using Dapper;

// Runs against the emulator by default (see README.md in this folder). To use BigQuery itself, set BQ_CONNECTION_STRING.
var connectionString = Environment.GetEnvironmentVariable("BQ_CONNECTION_STRING")
    ?? "ProjectId=test-project;Location=EU;DefaultDatasetId=test;Endpoint=http://localhost:9050;";

await using var connection = new BQConnection(connectionString);
await connection.OpenAsync();

var orders = $"{connection.Database}.quickstart_orders_{Guid.NewGuid():N}";
await connection.ExecuteAsync($"CREATE TABLE {orders} (Id INT64, Customer STRING, Amount FLOAT64, Created TIMESTAMP)");
try
{
    // Plain ADO.NET with parameters.
    await using (var insert = new BQCommand($"INSERT INTO {orders} (Id, Customer, Amount, Created) VALUES (@id, @customer, @amount, @created)", connection))
    {
        foreach (var (id, customer, amount) in new[] { (1, "Ada", 120.5), (2, "Grace", 80), (3, "Ada", 42.25) })
        {
            insert.Parameters.Clear();
            insert.Parameters.AddWithValue("id", id);
            insert.Parameters.AddWithValue("customer", customer);
            insert.Parameters.AddWithValue("amount", amount);
            insert.Parameters.AddWithValue("created", DateTimeOffset.UtcNow);
            await insert.ExecuteNonQueryAsync();
        }
    }

    await using (var select = new BQCommand($"SELECT Id, Customer FROM {orders} WHERE Customer IN UNNEST(@customers) ORDER BY Id", connection))
    {
        select.Parameters.AddWithValue("customers", new[] { "Ada", "Linus" });
        await using var reader = await select.ExecuteReaderAsync();
        while (await reader.ReadAsync())
            Console.WriteLine($"Order {reader.GetInt64(0)} by {reader.GetString(1)}");
    }

    // The same connection with Dapper.
    var totals = await connection.QueryAsync<CustomerTotal>(
        $"SELECT Customer, SUM(Amount) AS Total FROM {orders} WHERE Amount > @minimum GROUP BY Customer ORDER BY Customer", new { minimum = 50.0 });
    foreach (var total in totals)
        Console.WriteLine($"{total.Customer}: {total.Total}");

    // And with a DataTable.
    await using var all = new BQCommand($"SELECT * FROM {orders}", connection);
    using var table = new DataTable();
    table.Load(await all.ExecuteReaderAsync());
    Console.WriteLine($"{table.Rows.Count} rows, {table.Columns.Count} columns");
}
finally
{
    await connection.ExecuteAsync($"DROP TABLE {orders}");
}

internal sealed record CustomerTotal(string Customer, double Total);
