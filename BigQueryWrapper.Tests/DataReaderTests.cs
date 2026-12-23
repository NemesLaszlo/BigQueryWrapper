using System.Data;
using System.Data.Common;
using System.Diagnostics;
using System.Globalization;
using System.Text.Json.Nodes;
using Google.Cloud.BigQuery.V2;

namespace BigQueryWrapper.Tests;

public class DataReaderTests
{
    private FakeBigQuery _server = null!;
    private BQConnection _connection = null!;

    [SetUp]
    public void SetUp()
    {
        _server = new FakeBigQuery();
        _connection = _server.Connect();
    }

    [TearDown]
    public void TearDown()
    {
        _connection.Dispose();
        _server.Dispose();
    }

    private static IEnumerable<TestCaseData> Values()
    {
        static TestCaseData Case(string type, string raw, object expected) => new TestCaseData(type, raw, expected).SetName($"Reads {type} {raw}");

        yield return Case("STRING", "text", "text");
        yield return Case("INTEGER", "-9223372036854775808", long.MinValue);
        yield return Case("FLOAT", "12.5", 12.5);
        yield return Case("FLOAT64", "1.0E-5", 1.0E-5);
        yield return Case("NUMERIC", "12.5", 12.5m);
        yield return Case("BIGNUMERIC", "0.12345678901", 0.12345678901m);
        yield return Case("BOOLEAN", "true", true);
        yield return Case("BYTES", "AQI=", new byte[] { 1, 2 });
        yield return Case("DATE", "2026-02-28", new DateTime(2026, 2, 28));
        yield return Case("DATETIME", "2026-02-28T13:14:15.123456", new DateTime(2026, 2, 28, 13, 14, 15).AddTicks(1234560));
        yield return Case("TIMESTAMP", "1772284455000000", new DateTime(2026, 2, 28, 13, 14, 15, DateTimeKind.Utc));
        yield return Case("TIME", "13:14:15", new TimeSpan(13, 14, 15));
        yield return Case("JSON", "{\"a\":1}", "{\"a\":1}");
        yield return Case("GEOGRAPHY", "POINT(1 2)", "POINT(1 2)");
        yield return Case("INTERVAL", "0-0 1 2:3:4", "0-0 1 2:3:4");
        yield return Case("RANGE", "[2026-01-01, 2026-02-01)", "[2026-01-01, 2026-02-01)");
    }

    [TestCaseSource(nameof(Values))]
    public async Task Reads_every_type_in_any_culture(string type, string raw, object expected)
    {
        var culture = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("hu-HU"); // decimal comma
        try
        {
            await using var reader = await ReadRowAsync([$"c:{type}"], [raw]);

            using (Assert.EnterMultipleScope())
            {
                Assert.That(reader.GetValue(0), Is.EqualTo(expected));
                Assert.That(reader.GetValue(0), Is.TypeOf(expected.GetType()));
                Assert.That(reader.GetFieldType(0), Is.EqualTo(expected.GetType()));
            }
        }
        finally
        {
            CultureInfo.CurrentCulture = culture;
        }
    }

    [Test]
    public async Task Timestamps_are_UTC()
    {
        await using var reader = await ReadRowAsync(["c:TIMESTAMP"], ["1772284455000000"]);

        Assert.That(reader.GetDateTime(0).Kind, Is.EqualTo(DateTimeKind.Utc));
        Assert.That(reader.GetFieldValue<DateTimeOffset>(0).Offset, Is.EqualTo(TimeSpan.Zero));
    }

    [Test]
    public async Task NULL_is_DBNull()
    {
        await using var reader = await ReadRowAsync(["c:INTEGER"], [null]);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(reader.IsDBNull(0), Is.True);
            Assert.That(reader.GetValue(0), Is.EqualTo(DBNull.Value));
            Assert.That(reader.GetFieldValue<int?>(0), Is.Null);
            Assert.That(reader.GetFieldValue<object>(0), Is.EqualTo(DBNull.Value));
            Assert.That(() => reader.GetInt32(0), Throws.InstanceOf<InvalidCastException>().With.Message.Contains("'c' is NULL"));
            Assert.That(() => reader.GetFieldValue<string>(0), Throws.InstanceOf<InvalidCastException>());
        }
    }

    [Test]
    public async Task Reads_structs()
    {
        _server.StructFields = [new JsonObject { ["name"] = "n", ["type"] = "INT64", ["mode"] = "NULLABLE" }];
        await using var reader = await ReadRowAsync(["s:STRUCT"], [new { f = new[] { new { v = "7" } } }]);

        Assert.That(reader.GetFieldValue<Dictionary<string, object>>(0)["n"], Is.EqualTo(7L));
        Assert.That(reader.GetFieldType(0), Is.EqualTo(typeof(Dictionary<string, object>)));
    }

    [Test]
    public async Task Reads_arrays()
    {
        object[] array = [new { v = "1.5" }, new { v = "2.5" }];
        await using var reader = await ReadRowAsync(["a:NUMERIC:REPEATED"], [array]);

        Assert.That(reader.GetValue(0), Is.EqualTo(new[] { 1.5m, 2.5m }));
        Assert.That(reader.GetFieldType(0), Is.EqualTo(typeof(decimal[])));
    }

    [Test]
    public async Task Reads_arrays_of_types_the_client_library_does_not_know()
    {
        object[] array = [new { v = "0-0 1 0:0:0" }, new { v = "0-0 2 0:0:0" }];
        await using var reader = await ReadRowAsync(["a:INTERVAL:REPEATED"], [array]);

        Assert.That(reader.GetValue(0), Is.EqualTo(new[] { "0-0 1 0:0:0", "0-0 2 0:0:0" }));
        Assert.That(reader.GetFieldType(0), Is.EqualTo(typeof(string[])));
    }

    [Test]
    public async Task Reads_an_empty_array()
    {
        await using var reader = await ReadRowAsync(["a:INTEGER:REPEATED"], [Array.Empty<object>()]);

        Assert.That(reader.GetValue(0), Is.EqualTo(Array.Empty<long>()));
    }

    [Test]
    public async Task Decimals_lose_digits_only_past_their_precision_and_never_the_magnitude()
    {
        await using var reader = await ReadRowAsync(["a:BIGNUMERIC", "b:BIGNUMERIC"], ["0.12345678901234567890123456789012345678", "1" + new string('0', 30)]);

        Assert.That(reader.GetValue(0), Is.EqualTo(0.1234567890123456789012345678m));
        Assert.That(() => reader.GetValue(1), Throws.InstanceOf<OverflowException>());
    }

    [Test]
    public async Task GetValues_fills_what_fits()
    {
        await using var reader = await ReadRowAsync(["a:INTEGER", "b:STRING"], ["1", null]);
        var values = new object[3];

        Assert.That(reader.GetValues(values), Is.EqualTo(2));
        Assert.That(values, Is.EqualTo(new object?[] { 1L, DBNull.Value, null }));
        Assert.That(reader.GetValues(new object[1]), Is.EqualTo(1));
    }

    [Test]
    public async Task Refuses_conversions_that_would_invent_a_value()
    {
        await using var reader = await ReadRowAsync(["b:BYTES", "d:DATETIME", "t:TIME"], ["AQI=", "2026-02-28T13:14:15", "13:14:15"]);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(() => reader.GetString(0), Throws.InstanceOf<InvalidCastException>());
            Assert.That(() => reader.GetFieldValue<DateTimeOffset>(1), Throws.InstanceOf<InvalidCastException>());
            Assert.That(reader.GetString(2), Is.EqualTo("13:14:15"));
        }
    }

    [Test]
    public async Task Cancels_a_page_that_is_on_its_way()
    {
        _server.Pages = [[["1"]], [["2"]]];
        _server.PageDelay = TimeSpan.FromSeconds(5);
        await using var command = new BQCommand("SELECT", _connection);
        await using var reader = await command.ExecuteReaderAsync();
        await reader.ReadAsync();
        using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(300));
        var clock = Stopwatch.StartNew();

        await Assert.ThatAsync(() => reader.ReadAsync(cancellation.Token), Throws.InstanceOf<OperationCanceledException>());

        Assert.That(clock.Elapsed, Is.LessThan(TimeSpan.FromSeconds(3)));
    }

    [Test]
    public async Task Converts_with_GetFieldValue()
    {
        await using var reader = await ReadRowAsync(
            ["i:INTEGER", "d:DATE", "t:TIME", "g:STRING", "n:NUMERIC"],
            ["7", "2026-02-28", "13:14:15", "6f9619ff-8b86-d011-b42d-00c04fc964ff", "99999999999999999999999999999.999999999"]);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(reader.GetFieldValue<int>(0), Is.EqualTo(7));
            Assert.That(reader.GetFieldValue<short?>(0), Is.EqualTo((short)7));
            Assert.That(reader.GetFieldValue<DateOnly>(1), Is.EqualTo(new DateOnly(2026, 2, 28)));
            Assert.That(reader.GetFieldValue<TimeOnly>(2), Is.EqualTo(new TimeOnly(13, 14, 15)));
            Assert.That(reader.GetFieldValue<Guid>(3), Is.EqualTo(reader.GetGuid(3)));
            Assert.That(reader.GetFieldValue<BigQueryNumeric>(4), Is.EqualTo(BigQueryNumeric.MaxValue));
            Assert.That(() => reader.GetFieldValue<Guid>(0), Throws.InstanceOf<InvalidCastException>());
        }
    }

    [Test]
    public async Task Finds_columns_exactly_first_then_ignoring_case()
    {
        await using var reader = await ReadRowAsync(["ID:INTEGER", "id:INTEGER"], ["1", "2"]);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(reader["id"], Is.EqualTo(2));
            Assert.That(reader.GetOrdinal("Id"), Is.Zero);
            Assert.That(() => reader.GetOrdinal("x"), Throws.InstanceOf<IndexOutOfRangeException>());
            Assert.That(() => reader.GetValue(2), Throws.InstanceOf<IndexOutOfRangeException>());
        }
    }

    [Test]
    public async Task Copies_chunks_within_the_value()
    {
        await using var reader = await ReadRowAsync(["b:BYTES", "s:STRING"], ["AQID", "abc"]);
        var bytes = new byte[4];
        var chars = new char[4];

        using (Assert.EnterMultipleScope())
        {
            Assert.That(reader.GetBytes(0, 0, null, 0, 0), Is.EqualTo(3));
            Assert.That(reader.GetBytes(0, 1, bytes, 1, 4), Is.EqualTo(2));
            Assert.That(bytes, Is.EqualTo(new byte[] { 0, 2, 3, 0 }));
            Assert.That(reader.GetBytes(0, 3, bytes, 0, 4), Is.Zero);
            Assert.That(reader.GetChars(1, 0, chars, 0, 2), Is.EqualTo(2));
        }
    }

    [Test]
    public async Task Follows_pages([Values] bool isAsync)
    {
        _server.Pages = [[["1"], ["2"]], [], [["3"]]];
        await using var command = new BQCommand("SELECT", _connection);
        await using var reader = await command.ExecuteReaderAsync();
        var values = new List<long>();

        while (isAsync ? await reader.ReadAsync() : reader.Read())
            values.Add(reader.GetInt64(0));

        Assert.That(values, Is.EqualTo(new[] { 1L, 2L, 3L }));
        Assert.That(() => reader.GetValue(0), Throws.InvalidOperationException);
    }

    [Test]
    public void Loads_into_a_DataTable()
    {
        _server.Columns = ["id:INTEGER:REQUIRED", "name:STRING"];
        _server.Pages = [[["1", "a"], ["2", null]]];
        using var command = new BQCommand("SELECT", _connection);
        using var reader = command.ExecuteReader();
        using var table = new DataTable();

        table.Load(reader);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(table.Rows, Has.Count.EqualTo(2));
            Assert.That(table.Columns["id"]!.DataType, Is.EqualTo(typeof(long)));
            Assert.That(table.Rows[1]["name"], Is.EqualTo(DBNull.Value));
        }
    }

    [Test]
    public async Task A_statement_without_a_result_has_no_columns()
    {
        _server.Columns = [];
        _server.Pages = [];
        await using var command = new BQCommand("CREATE TABLE t (id INT64)", _connection);
        await using var reader = await command.ExecuteReaderAsync();

        using (Assert.EnterMultipleScope())
        {
            Assert.That(reader.FieldCount, Is.Zero);
            Assert.That(reader.HasRows, Is.False);
            Assert.That(reader.RecordsAffected, Is.EqualTo(-1));
            Assert.That(await reader.ReadAsync(), Is.False);
        }
    }

    [Test]
    public async Task Refuses_values_before_Read_and_after_Close()
    {
        await using var command = new BQCommand("SELECT 1", _connection);
        await using var reader = await command.ExecuteReaderAsync();

        Assert.That(() => reader.GetValue(0), Throws.InvalidOperationException.With.Message.Contains("Read()"));
        await reader.ReadAsync();
        await reader.CloseAsync();
        Assert.That(() => reader.Read(), Throws.InvalidOperationException.With.Message.Contains("closed"));
    }

    [Test]
    public async Task CloseConnection_closes_the_connection_with_the_reader()
    {
        await _connection.OpenAsync();
        await using var command = new BQCommand("SELECT 1", _connection);

        var reader = await command.ExecuteReaderAsync(CommandBehavior.CloseConnection);
        await reader.DisposeAsync();

        Assert.That(_connection.State, Is.EqualTo(ConnectionState.Closed));
    }

    private async Task<DbDataReader> ReadRowAsync(string[] columns, object?[] row)
    {
        _server.Columns = columns;
        _server.Pages = [[row]];
        await using var command = new BQCommand("SELECT", _connection);
        var reader = await command.ExecuteReaderAsync();
        Assert.That(await reader.ReadAsync(), Is.True);
        return reader;
    }
}
