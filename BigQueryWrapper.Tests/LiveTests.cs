using System.Data;
using Dapper;
using Google.Apis.Auth.OAuth2;

namespace BigQueryWrapper.Tests;

/// <summary>
/// Tests against BigQuery or an emulator, skipped unless configured. The connection comes from environment variables;
/// nothing secret lives in the repository:
/// <list type="bullet">
/// <item>BQ_TEST_PROJECT: the project id (required, the tests are skipped without it)</item>
/// <item>BQ_TEST_LOCATION: the location, default europe-west4</item>
/// <item>BQ_TEST_DATASET: a dataset the tests may create tables in, default test</item>
/// <item>BQ_TEST_CREDENTIAL_FILE: path of a service account key; without it Application Default Credentials are used</item>
/// <item>BQ_TEST_ENDPOINT: base URL of an emulator, for example http://localhost:9050; no credential is needed then</item>
/// </list>
/// </summary>
[Category("Live")]
public class LiveTests
{
    private BQConnection _connection = null!;

    private static bool IsEmulator => !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("BQ_TEST_ENDPOINT"));

    [SetUp]
    public void SetUp()
    {
        var project = Environment.GetEnvironmentVariable("BQ_TEST_PROJECT");
        if (string.IsNullOrWhiteSpace(project))
            Assert.Ignore("BQ_TEST_PROJECT is not set.");

        var credentialFile = Environment.GetEnvironmentVariable("BQ_TEST_CREDENTIAL_FILE");
        var credential = string.IsNullOrWhiteSpace(credentialFile)
            ? null
            : CredentialFactory.FromFile<ServiceAccountCredential>(credentialFile).ToGoogleCredential();
        _connection = new BQConnection(new BQConnectionInfo(project!,
            Environment.GetEnvironmentVariable("BQ_TEST_LOCATION") ?? "europe-west4", credential,
            defaultDatasetId: Environment.GetEnvironmentVariable("BQ_TEST_DATASET") ?? "test",
            endpoint: Environment.GetEnvironmentVariable("BQ_TEST_ENDPOINT")));
    }

    [TearDown]
    public void TearDown() => _connection?.Dispose();

    [Test]
    public async Task Reads_every_type()
    {
        await using var command = new BQCommand("""
            SELECT 'text' AS s, 42 AS i, 12.5 AS f, NUMERIC '1.25' AS n, TRUE AS b, b'ab' AS y, DATE '2026-02-28' AS d,
                   DATETIME '2026-02-28 13:14:15' AS dt, TIMESTAMP '2026-02-28 13:14:15+00' AS ts, TIME '13:14:15' AS t,
                   [1, 2] AS a, CAST(NULL AS STRING) AS missing
            """, _connection);
        await using var reader = await command.ExecuteReaderAsync();
        Assert.That(await reader.ReadAsync(), Is.True);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(reader["s"], Is.EqualTo("text"));
            Assert.That(reader["i"], Is.EqualTo(42L));
            Assert.That(reader["f"], Is.EqualTo(12.5));
            Assert.That(reader["n"], Is.EqualTo(1.25m));
            Assert.That(reader["b"], Is.EqualTo(true));
            Assert.That(reader["y"], Is.EqualTo("ab"u8.ToArray()));
            Assert.That(reader["d"], Is.EqualTo(new DateTime(2026, 2, 28)));
            Assert.That(reader["dt"], Is.EqualTo(new DateTime(2026, 2, 28, 13, 14, 15)));
            Assert.That(reader["ts"], Is.EqualTo(new DateTime(2026, 2, 28, 13, 14, 15, DateTimeKind.Utc)));
            Assert.That(reader["t"], Is.EqualTo(new TimeSpan(13, 14, 15)));
            Assert.That(reader["a"], Is.EqualTo(new[] { 1L, 2L }));
            Assert.That(reader["missing"], Is.EqualTo(DBNull.Value));
        }
    }

    [Test]
    public async Task Creates_inserts_selects_and_drops()
    {
        // Qualified with the dataset: emulators do not apply the default dataset to DDL.
        var table = $"{_connection.Database}.wrapper_test_{Guid.NewGuid():N}";
        await _connection.ExecuteAsync($"CREATE TABLE {table} (id INT64, name STRING, amount FLOAT64, created TIMESTAMP)");
        try
        {
            await using var insert = new BQCommand($"INSERT INTO {table} (id, name, amount, created) VALUES (@id, @name, @amount, @created)", _connection);
            insert.Parameters.AddWithValue("id", 1L);
            insert.Parameters.Add(new BQParameter("name", DbType.String, DBNull.Value));
            insert.Parameters.AddWithValue("amount", 12.5);
            insert.Parameters.AddWithValue("created", DateTimeOffset.UtcNow);
            var inserted = await insert.ExecuteNonQueryAsync();
            if (!IsEmulator) // emulators do not report DML statistics
                Assert.That(inserted, Is.EqualTo(1));

            var row = await _connection.QuerySingleAsync($"SELECT id, name, amount FROM {table} WHERE id = @id", new { id = 1 });
            Assert.That((object?)row.name, Is.Null);
            Assert.That((double)row.amount, Is.EqualTo(12.5));
        }
        finally
        {
            await _connection.ExecuteAsync($"DROP TABLE {table}");
        }
    }

    [Test]
    public async Task Filters_with_an_array()
    {
        // Strings: the emulator treats every array parameter as ARRAY<STRING>.
        await using var command = new BQCommand("SELECT COUNT(*) FROM UNNEST(['a', 'b', 'c']) AS n WHERE n IN UNNEST(@ids)", _connection);
        command.Parameters.AddWithValue("ids", new[] { "a", "c", "x" });

        Assert.That(await command.ExecuteScalarAsync(), Is.EqualTo(2L));
    }

    [Test]
    public void Reports_a_syntax_error()
    {
        using var command = new BQCommand("SELEC 1", _connection);

        Assert.That(() => command.ExecuteNonQueryAsync(), Throws.InstanceOf<Google.GoogleApiException>());
    }

    [Test]
    public async Task Rolls_back_a_transaction()
    {
        if (IsEmulator)
            Assert.Ignore("Emulators have no sessions.");

        await using var transaction = await _connection.BeginTransactionAsync();
        await using var command = new BQCommand("SELECT 1", _connection, (BQTransaction)transaction);
        Assert.That(await command.ExecuteScalarAsync(), Is.EqualTo(1L));
        await transaction.RollbackAsync();
    }
}
