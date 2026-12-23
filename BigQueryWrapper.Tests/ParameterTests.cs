using System.Data;
using System.Globalization;
using Google.Cloud.BigQuery.V2;

namespace BigQueryWrapper.Tests;

/// <summary>Checks the parameters as BigQuery receives them.</summary>
public class ParameterTests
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

    private static IEnumerable<TestCaseData> InferredTypes()
    {
        static TestCaseData Case(object value, string type, string sent) => new(value, type, sent) { TestName = $"Infers {type} from {value.GetType().Name} {sent}" };

        yield return Case("text", "STRING", "text");
        yield return Case('c', "STRING", "c");
        yield return Case(new Guid("6f9619ff-8b86-d011-b42d-00c04fc964ff"), "STRING", "6f9619ff-8b86-d011-b42d-00c04fc964ff");
        yield return Case(true, "BOOL", "TRUE");
        yield return Case((byte)7, "INTEGER", "7");
        yield return Case((short)-7, "INTEGER", "-7");
        yield return Case(uint.MaxValue, "INTEGER", "4294967295");
        yield return Case(long.MinValue, "INTEGER", "-9223372036854775808");
        yield return Case(DayOfWeek.Friday, "INTEGER", "5");
        yield return Case(12.5, "FLOAT", "12.5");
        yield return Case(12.5m, "NUMERIC", "12.5");
        yield return Case(0.1234567891m, "BIGNUMERIC", "0.1234567891");
        yield return Case(new byte[] { 1, 2 }, "BYTES", "AQI=");
        yield return Case(new DateOnly(2026, 2, 28), "DATE", "2026-02-28");
        yield return Case(new TimeOnly(13, 14, 15), "TIME", "13:14:15.000000");
        yield return Case(new TimeSpan(13, 14, 15), "TIME", "13:14:15.000000");
        yield return Case(new DateTime(2026, 2, 28, 13, 14, 15), "DATETIME", "2026-02-28 13:14:15");
        yield return Case(new DateTimeOffset(2026, 2, 28, 13, 14, 15, TimeSpan.FromHours(1)), "TIMESTAMP", "2026-02-28 13:14:15+01:00");
    }

    [TestCaseSource(nameof(InferredTypes))]
    public async Task Infers_the_type_from_the_value(object value, string type, string sent)
    {
        var parameter = await SendAsync(new BQParameter("p", value));

        Assert.That(parameter, Is.EqualTo((type, sent)));
    }

    [TestCase(DbType.Byte, 7, "INTEGER", "7")]
    [TestCase(DbType.UInt32, 7, "INTEGER", "7")]
    [TestCase(DbType.UInt64, 7, "INTEGER", "7")]
    [TestCase(DbType.Decimal, 7, "NUMERIC", "7")]
    [TestCase(DbType.Decimal, 1.5, "FLOAT", "1.5")]
    [TestCase(DbType.Double, 7, "FLOAT", "7")]
    [TestCase(DbType.Object, "x", "STRING", "x")]
    [TestCase(DbType.String, DayOfWeek.Friday, "STRING", "Friday")]
    public async Task Uses_the_DbType(DbType dbType, object value, string type, string sent) =>
        Assert.That(await SendAsync(new BQParameter("p", dbType, value)), Is.EqualTo((type, sent)));

    [Test]
    public async Task Sends_null_and_DBNull_as_a_typed_NULL([Values] bool isDBNull) =>
        Assert.That(await SendAsync(new BQParameter("p", DbType.Int32, isDBNull ? DBNull.Value : null)), Is.EqualTo(("INTEGER", (string?)null)));

    [Test]
    public async Task BigQueryType_wins_over_DbType() =>
        Assert.That(await SendAsync(new BQParameter("p", BigQueryDbType.Json, "{}") { DbType = DbType.String }), Is.EqualTo(("JSON", "{}")));

    [Test]
    public async Task Sends_lists_as_arrays()
    {
        await RunAsync(new BQParameter("ids", new List<int> { 1, 2 }), new BQParameter("none", Array.Empty<string>()),
            new BQParameter("mixed", new[] { 1.5m, 0.1234567891m }), new BQParameter("guids", new[] { Guid.Empty }));

        var sent = _server.Queries[0]["queryParameters"]!.AsArray();
        using (Assert.EnterMultipleScope())
        {
            Assert.That((string?)sent[0]!["parameterType"]!["type"], Is.EqualTo("ARRAY"));
            Assert.That((string?)sent[0]!["parameterType"]!["arrayType"]!["type"], Is.EqualTo("INTEGER"));
            Assert.That(sent[0]!["parameterValue"]!["arrayValues"]!.AsArray().Select(v => (string?)v!["value"]), Is.EqualTo(new[] { "1", "2" }));
            Assert.That((string?)sent[1]!["parameterType"]!["arrayType"]!["type"], Is.EqualTo("STRING"));
            Assert.That((string?)sent[2]!["parameterType"]!["arrayType"]!["type"], Is.EqualTo("BIGNUMERIC"));
            Assert.That((string?)sent[3]!["parameterType"]!["arrayType"]!["type"], Is.EqualTo("STRING"));
        }
    }

    private static IEnumerable<TestCaseData> Unusable()
    {
        yield return new TestCaseData(new BQParameter("p", (object?)null)).SetName("Rejects an untyped NULL");
        yield return new TestCaseData(new BQParameter("p", new object())).SetName("Rejects an unsupported type");
        yield return new TestCaseData(new BQParameter("p", new int?[] { 1, null })).SetName("Rejects NULL in an array");
        yield return new TestCaseData(new BQParameter("p", ulong.MaxValue)).SetName("Rejects an ulong beyond INT64");
        yield return new TestCaseData(new BQParameter("p", TimeSpan.FromHours(25))).SetName("Rejects a TimeSpan of a day or more");
        yield return new TestCaseData(new BQParameter("p", TimeSpan.FromHours(-2))).SetName("Rejects a negative TimeSpan");
    }

    [TestCaseSource(nameof(Unusable))]
    public void Names_the_parameter_that_cannot_be_sent(BQParameter parameter) =>
        Assert.That(() => RunAsync(parameter), Throws.InvalidOperationException.With.Message.StartsWith("Parameter 'p' cannot be sent"));

    [Test]
    public async Task Sends_a_local_time_as_a_UTC_timestamp()
    {
        var local = new DateTime(2026, 2, 28, 13, 14, 15, DateTimeKind.Local);

        var sent = await SendAsync(new BQParameter("p", BigQueryDbType.Timestamp, local));

        Assert.That(sent.Type, Is.EqualTo("TIMESTAMP"));
        Assert.That(DateTimeOffset.Parse(sent.Value!, CultureInfo.InvariantCulture), Is.EqualTo(new DateTimeOffset(local)));
    }

    [Test]
    public async Task Drops_the_at_sign_from_names()
    {
        await RunAsync(new BQParameter("@id", 1));

        Assert.That((string?)_server.Queries[0]["queryParameters"]![0]!["name"], Is.EqualTo("id"));
    }

    [Test]
    public void Collection_finds_names_with_and_without_the_at_sign()
    {
        var parameters = new BQCommand().Parameters;
        parameters.AddWithValue("@Id", 1);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(parameters.Contains("id"), Is.True);
            Assert.That(parameters["@ID"].Value, Is.EqualTo(1));
            Assert.That(() => parameters["other"], Throws.ArgumentException);
            Assert.That(() => parameters.AddRange(new object[] { new BQParameter("x", 1), "wrong" }), Throws.ArgumentException);
            Assert.That(parameters, Has.Count.EqualTo(1));
        }
    }

    [Test]
    public void DbType_reads_back()
    {
        var parameter = new BQParameter("p", 1.5m);
        Assert.That(parameter.DbType, Is.EqualTo(DbType.Decimal));
        parameter.DbType = DbType.Guid;
        Assert.That(parameter.DbType, Is.EqualTo(DbType.Guid));
        parameter.ResetDbType();
        Assert.That(parameter.DbType, Is.EqualTo(DbType.Decimal));
        Assert.That(new BQParameter().DbType, Is.EqualTo(DbType.String));
    }

    private async Task RunAsync(params BQParameter[] parameters)
    {
        using var command = new BQCommand("SELECT 1", _connection);
        command.Parameters.AddRange(parameters);
        await command.ExecuteNonQueryAsync();
    }

    private async Task<(string? Type, string? Value)> SendAsync(BQParameter parameter)
    {
        await RunAsync(parameter);
        var sent = _server.Queries[0]["queryParameters"]![0]!;
        return ((string?)sent["parameterType"]!["type"], (string?)sent["parameterValue"]!["value"]);
    }
}
