using System.Data;
using System.Data.Common;
using System.Net;
using Dapper;
using Google;

namespace BigQueryWrapper.Tests;

public class CommandTests
{
    private FakeBigQuery _server = null!;
    private BQConnection _connection = null!;

    [SetUp]
    public void SetUp()
    {
        _server = new FakeBigQuery();
        _connection = _server.Connect(dataset: "sales");
    }

    [TearDown]
    public void TearDown()
    {
        _connection.Dispose();
        _server.Dispose();
    }

    [Test]
    public async Task Sends_the_query_with_the_default_dataset()
    {
        await using var command = new BQCommand("SELECT 1", _connection);
        await command.ExecuteNonQueryAsync();

        var query = _server.Queries[0];
        using (Assert.EnterMultipleScope())
        {
            Assert.That((string?)query["query"], Is.EqualTo("SELECT 1"));
            Assert.That((bool?)query["useLegacySql"], Is.False);
            Assert.That((string?)query["defaultDataset"]!["datasetId"], Is.EqualTo("sales"));
            Assert.That((string?)query["defaultDataset"]!["projectId"], Is.EqualTo("test-project"));
            Assert.That(command.LastJobId, Is.EqualTo(_server.JobIds[0]));
        }
    }

    [Test]
    public async Task Uses_the_project_of_the_default_dataset()
    {
        await using var connection = _server.Connect(dataset: "sales", datasetProject: "other");
        await using var command = new BQCommand("SELECT 1", connection);
        await command.ExecuteNonQueryAsync();

        var query = _server.Queries[0];
        Assert.That((string?)query["defaultDataset"]!["projectId"], Is.EqualTo("other"));
        Assert.That((string?)query["connectionProperties"]![0]!["value"], Is.EqualTo("other"));
    }

    [Test]
    public async Task ExecuteScalar_tells_a_value_from_NULL_and_from_no_row([Values] bool isAsync)
    {
        await using var command = new BQCommand("SELECT", _connection);
        async Task<object?> RunAsync() => isAsync ? await command.ExecuteScalarAsync() : command.ExecuteScalar();

        Assert.That(await RunAsync(), Is.EqualTo(1L));
        _server.Pages = [[[null]]];
        Assert.That(await RunAsync(), Is.EqualTo(DBNull.Value));
        _server.Pages = [];
        Assert.That(await RunAsync(), Is.Null);
    }

    [Test]
    public async Task ExecuteNonQuery_returns_the_affected_rows([Values] bool isAsync)
    {
        _server.Pages = [];
        _server.DmlAffectedRows = 3;
        await using var command = new BQCommand("DELETE", _connection);

        Assert.That(isAsync ? await command.ExecuteNonQueryAsync() : command.ExecuteNonQuery(), Is.EqualTo(3));
    }

    [Test]
    public async Task Reports_the_error_of_a_failed_job()
    {
        _server.Failure = ("BAD", "Syntax error at [1:1]");
        using var command = new BQCommand("BAD", _connection);

        var error = await Assert.ThrowsAsync<GoogleApiException>(() => command.ExecuteNonQueryAsync());

        Assert.That(error!.Error.Errors[0].Message, Is.EqualTo("Syntax error at [1:1]"));
    }

    [Test]
    public async Task Cancels_the_job_on_timeout_and_can_run_again()
    {
        _server.NeverFinish = true;
        await using var command = new BQCommand("SELECT 1", _connection) { CommandTimeout = 1 };

        await Assert.ThrowsAsync<TimeoutException>(() => command.ExecuteNonQueryAsync());
        Assert.That(_server.CancelledJobs, Is.EqualTo(_server.JobIds));

        _server.NeverFinish = false;
        Assert.That(await command.ExecuteScalarAsync(), Is.EqualTo(1L));
    }

    [Test]
    public async Task Cancels_the_job_when_the_token_is_cancelled()
    {
        _server.NeverFinish = true;
        await using var command = new BQCommand("SELECT 1", _connection);
        using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(500));

        Assert.That(() => command.ExecuteNonQueryAsync(cancellation.Token), Throws.InstanceOf<OperationCanceledException>());

        Assert.That(_server.CancelledJobs, Is.EqualTo(_server.JobIds));
    }

    [Test]
    public async Task Cancels_a_job_whose_creation_was_not_answered_yet()
    {
        _server.InsertDelay = TimeSpan.FromSeconds(2);
        await using var command = new BQCommand("SELECT 1", _connection);
        using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(500));

        await Assert.ThatAsync(() => command.ExecuteNonQueryAsync(cancellation.Token), Throws.InstanceOf<OperationCanceledException>());

        Assert.That(_server.CancelledJobs, Is.EqualTo(_server.JobIds).And.Not.Empty);
    }

    [Test]
    public async Task Does_not_ask_again_for_a_job_that_has_already_failed()
    {
        _server.FinishAtOnce = true;
        _server.Failure = ("SELECT", "Table not found");
        _server.PollStatus = HttpStatusCode.Forbidden;
        await using var command = new BQCommand("SELECT 1", _connection);

        await Assert.ThatAsync(() => command.ExecuteNonQueryAsync(),
            Throws.InstanceOf<GoogleApiException>().With.Message.Contains("Table not found"));

        Assert.That(_server.CancelledJobs, Is.Empty);
    }

    [Test]
    public async Task Continues_with_the_job_when_its_creation_was_repeated()
    {
        _server.ConflictOnInsert = true;
        await using var command = new BQCommand("SELECT 1", _connection);

        Assert.That(await command.ExecuteScalarAsync(), Is.EqualTo(1L));

        Assert.That(_server.JobIds, Has.Length.EqualTo(1));
        Assert.That(_server.CancelledJobs, Is.Empty);
    }

    [TestCase(HttpStatusCode.NotImplemented)]
    [TestCase(HttpStatusCode.Forbidden)]
    public async Task Cancels_the_job_when_waiting_for_it_fails(HttpStatusCode status)
    {
        _server.PollStatus = status;
        await using var command = new BQCommand("SELECT 1", _connection);

        await Assert.ThatAsync(() => command.ExecuteNonQueryAsync(), Throws.InstanceOf<GoogleApiException>());

        Assert.That(_server.CancelledJobs, Is.EqualTo(_server.JobIds).And.Not.Empty);
    }

    [Test]
    public async Task Cancel_does_not_throw_when_BigQuery_refuses()
    {
        _server.NeverFinish = true;
        _server.RefuseCancel = true;
        await using var command = new BQCommand("SELECT 1", _connection);
        var running = command.ExecuteNonQueryAsync();
        Assert.That(() => _server.JobIds, Is.Not.Empty.After(5000, 20));

        Assert.That(command.Cancel, Throws.Nothing);

        Assert.That(_server.CancelledJobs, Is.EqualTo(_server.JobIds));
        _server.NeverFinish = false;
        await running;
    }

    [Test]
    public async Task Refuses_to_run_twice_at_once_and_Cancel_reaches_the_job()
    {
        _server.NeverFinish = true;
        await using var command = new BQCommand("SELECT 1", _connection);
        var running = command.ExecuteNonQueryAsync();
        Assert.That(() => _server.JobIds, Is.Not.Empty.After(5000, 20));

        await Assert.ThrowsAsync<InvalidOperationException>(() => command.ExecuteNonQueryAsync());
        command.Cancel();
        Assert.That(_server.CancelledJobs, Is.EqualTo(_server.JobIds));

        _server.NeverFinish = false;
        await running;
    }

    [Test]
    public void Timeout_comes_from_the_connection_unless_set()
    {
        using var command = _connection.CreateCommand();
        Assert.That(command.CommandTimeout, Is.EqualTo(30));
        command.CommandTimeout = 5;
        Assert.That(command.CommandTimeout, Is.EqualTo(5));
        Assert.That(() => command.CommandTimeout = -1, Throws.InstanceOf<ArgumentOutOfRangeException>());
    }

    [Test]
    public async Task Zero_timeout_means_no_limit()
    {
        await using var command = new BQCommand("SELECT 1", _connection) { CommandTimeout = 0 };

        Assert.That(await command.ExecuteScalarAsync(), Is.EqualTo(1L));
    }

    [Test]
    public void Refuses_what_BigQuery_cannot_do()
    {
        using var command = new BQCommand("SELECT 1", _connection);
        using var unconnected = new BQCommand { CommandText = "SELECT 1" };
        using var empty = _connection.CreateCommand();

        using (Assert.EnterMultipleScope())
        {
            Assert.That(() => command.CommandType = CommandType.StoredProcedure, Throws.InstanceOf<NotSupportedException>());
            Assert.That(() => command.ExecuteReader(CommandBehavior.SchemaOnly), Throws.InstanceOf<NotSupportedException>());
            Assert.That(() => unconnected.ExecuteNonQuery(), Throws.InvalidOperationException);
            Assert.That(() => empty.ExecuteNonQuery(), Throws.InvalidOperationException);
            Assert.That(_server.Queries, Is.Empty);
        }
    }

    [Test]
    public async Task Commits_in_one_session()
    {
        await using (var transaction = await _connection.BeginTransactionAsync())
        {
            await using var command = new BQCommand("UPDATE", _connection, (BQTransaction)transaction);
            await command.ExecuteNonQueryAsync();
            await transaction.CommitAsync();
            await Assert.ThrowsAsync<InvalidOperationException>(() => command.ExecuteNonQueryAsync());
        }

        Assert.That(_server.Texts, Is.EqualTo(new[] { "SELECT 1", "BEGIN TRANSACTION", "UPDATE", "COMMIT TRANSACTION" }));
        Assert.That((bool?)_server.Queries[0]["createSession"], Is.True);
        Assert.That(_server.Queries.Skip(1).Select(q => (string?)q["connectionProperties"]![0]!["value"]), Is.All.EqualTo("session-1"));
    }

    [Test]
    public async Task Rolls_back_when_disposed_without_a_commit([Values] bool isAsync)
    {
        if (isAsync)
            await (await _connection.BeginTransactionAsync()).DisposeAsync();
        else
            _connection.BeginTransaction().Dispose();

        Assert.That(_server.Texts, Is.EqualTo(new[] { "SELECT 1", "BEGIN TRANSACTION", "ROLLBACK TRANSACTION" }));
    }

    [Test]
    public async Task Finds_the_session_of_a_job_that_finished_at_once()
    {
        _server.FinishAtOnce = true; // the answer to the creation has no session yet

        await using var transaction = (BQTransaction)await _connection.BeginTransactionAsync();

        Assert.That(transaction.BigQuerySessionId, Is.EqualTo("session-1"));
    }

    [Test]
    public async Task Rolls_back_once()
    {
        await using (var transaction = await _connection.BeginTransactionAsync())
            await transaction.RollbackAsync();

        Assert.That(_server.Texts.Count(t => t == "ROLLBACK TRANSACTION"), Is.EqualTo(1));
    }

    [Test]
    public async Task Rolls_back_after_a_failed_commit_without_hiding_the_error()
    {
        _server.Failure = ("COMMIT", "aborted due to concurrent update");

        await Assert.ThrowsAsync<GoogleApiException>(async () =>
        {
            await using var transaction = await _connection.BeginTransactionAsync();
            await transaction.CommitAsync();
        });

        Assert.That(_server.Texts[^1], Is.EqualTo("ROLLBACK TRANSACTION"));
    }

    [Test]
    public void Reports_snapshot_isolation()
    {
        using var transaction = _connection.BeginTransaction(IsolationLevel.ReadCommitted);
        Assert.That(transaction.IsolationLevel, Is.EqualTo(IsolationLevel.Snapshot));
        Assert.That(() => _connection.BeginTransaction(IsolationLevel.Serializable), Throws.InstanceOf<NotSupportedException>());
    }

    [Test]
    public async Task Connection_follows_the_ADO_NET_states()
    {
        var states = new List<ConnectionState>();
        _connection.StateChange += (_, e) => states.Add(e.CurrentState);

        await _connection.OpenAsync();
        await _connection.CloseAsync();
        await _connection.OpenAsync();
        _connection.ChangeDatabase("other");

        Assert.That(states, Is.EqualTo(new[] { ConnectionState.Open, ConnectionState.Closed, ConnectionState.Open }));
        Assert.That(_connection.Database, Is.EqualTo("other"));
        Assert.That(_connection.DataSource, Is.EqualTo("test-project"));

        await _connection.DisposeAsync();
        Assert.That(() => _connection.Open(), Throws.InstanceOf<ObjectDisposedException>());
        Assert.That(() => new BQCommand("SELECT 1", _connection).ExecuteNonQuery(), Throws.InstanceOf<ObjectDisposedException>());
        Assert.That(() => new BQConnection().Open(), Throws.InvalidOperationException);
    }

    [Test]
    public void Keeps_one_client_until_the_settings_change()
    {
        var client = _connection.GetBigQueryClient();
        _connection.ChangeDatabase("other");
        Assert.That(_connection.GetBigQueryClient(), Is.SameAs(client));

        _connection.ConnectionInfo = new BQConnectionInfo("another", "EU", endpoint: _server.Endpoint);
        Assert.That(_connection.GetBigQueryClient(), Is.Not.SameAs(client));
    }

    [Test]
    public void Provider_factory_creates_everything()
    {
        var factory = DbProviderFactories.GetFactory(_connection)!;

        using (Assert.EnterMultipleScope())
        {
            Assert.That(factory, Is.SameAs(BQProviderFactory.Instance));
            Assert.That(factory.CreateConnection(), Is.TypeOf<BQConnection>());
            Assert.That(factory.CreateCommand(), Is.TypeOf<BQCommand>());
            Assert.That(factory.CreateParameter(), Is.TypeOf<BQParameter>());
        }
    }

    private sealed record Order(long Id, string? Name, decimal Amount);

    [Test]
    public async Task Works_with_Dapper()
    {
        _server.Columns = ["Id:INTEGER", "Name:STRING", "Amount:NUMERIC"];
        _server.Pages = [[["1", "first", "12.5"], ["2", null, "3"]]];

        var orders = await _connection.QueryAsync<Order>("SELECT * FROM orders WHERE name = @name AND amount > @min AND id IN @ids",
            new { name = "x", min = 1.5m, ids = new[] { 1, 2 } });

        Assert.That(orders, Is.EqualTo(new[] { new Order(1, "first", 12.5m), new Order(2, null, 3m) }));
        Assert.That(_server.Queries[0]["queryParameters"]!.AsArray().Select(p => (string?)p!["parameterType"]!["type"]),
            Is.EqualTo(new[] { "STRING", "NUMERIC", "INTEGER", "INTEGER" }));
    }
}
