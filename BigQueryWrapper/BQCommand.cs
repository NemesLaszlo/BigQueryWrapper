using System.Data;
using System.Data.Common;
using System.Diagnostics.CodeAnalysis;
using System.Net;
using Google;
using Google.Api.Gax;
using Google.Apis.Bigquery.v2.Data;
using Google.Cloud.BigQuery.V2;

namespace BigQueryWrapper;

/// <summary>A GoogleSQL statement or script to run on BigQuery. Parameters are named: <c>@name</c> in the text.</summary>
public class BQCommand : DbCommand
{
    private static readonly TimeSpan CancelRequestTimeout = TimeSpan.FromSeconds(10);

    // Short queries finish in well under a second, so polling starts fast and slows down to one request a second.
    private static readonly TimeSpan FirstPollDelay = TimeSpan.FromMilliseconds(100);
    private static readonly TimeSpan MaxPollDelay = TimeSpan.FromSeconds(1);
    private const double PollDelayMultiplier = 1.5;

    // "No limit" for the client library, which has no such setting and computes a deadline from the value.
    private static readonly TimeSpan NoLimit = TimeSpan.FromDays(365);

    private readonly BQParameterCollection _parameters = new();
    private int? _commandTimeout;
    private string _commandText = "";
    private int _isRunning;
    private volatile RunningJob? _currentJob;

    /// <summary>Creates a command; set <see cref="DbCommand.Connection"/> and <see cref="CommandText"/> before running it.</summary>
    public BQCommand()
    {
    }

    /// <summary>Creates a command on a connection, optionally inside a transaction.</summary>
    public BQCommand(BQConnection connection, BQTransaction? transaction = null)
    {
        DbConnection = connection;
        DbTransaction = transaction;
    }

    /// <summary>Creates a command with its text, optionally inside a transaction.</summary>
    public BQCommand(string commandText, BQConnection connection, BQTransaction? transaction = null) : this(connection, transaction) =>
        CommandText = commandText;

    /// <summary>The GoogleSQL statement or script.</summary>
    [AllowNull]
    public override string CommandText
    {
        get => _commandText;
        set => _commandText = value ?? "";
    }

    /// <summary>
    /// Seconds the command may run before its job is cancelled and a <see cref="TimeoutException"/> is thrown; 0 means no
    /// limit. Defaults to the connection's timeout.
    /// </summary>
    public override int CommandTimeout
    {
        get => _commandTimeout ?? DbConnection?.ConnectionTimeout ?? BQConnectionInfo.DefaultTimeoutSeconds;
        set
        {
            ArgumentOutOfRangeException.ThrowIfNegative(value);
            _commandTimeout = value;
        }
    }

    /// <summary>The command's parameters.</summary>
    public new BQParameterCollection Parameters => _parameters;

    /// <summary>Always <see cref="CommandType.Text"/>; call a procedure with a <c>CALL</c> statement.</summary>
    public override CommandType CommandType
    {
        get => CommandType.Text;
        set
        {
            if (value != CommandType.Text)
                throw new NotSupportedException("Only CommandType.Text is supported; run a stored procedure with a CALL statement.");
        }
    }

    /// <summary>Not used by BigQuery; kept for data adapters.</summary>
    public override UpdateRowSource UpdatedRowSource { get; set; } = UpdateRowSource.None;

    /// <inheritdoc/>
    public override bool DesignTimeVisible { get; set; }

    /// <summary>The id of the last BigQuery job this command started, for looking it up in the console or the audit logs.</summary>
    public string? LastJobId => _currentJob?.Reference.JobId;

    /// <inheritdoc/>
    protected override DbParameterCollection DbParameterCollection => _parameters;

    /// <inheritdoc/>
    protected sealed override DbConnection? DbConnection { get; set; }

    /// <inheritdoc/>
    protected sealed override DbTransaction? DbTransaction { get; set; }

    /// <summary>Asks BigQuery to start a session with this job.</summary>
    internal bool CreateSession { get; init; }

    /// <inheritdoc/>
    protected override DbParameter CreateDbParameter() => new BQParameter();

    /// <summary>Does nothing: BigQuery has no prepared statements.</summary>
    public override void Prepare()
    {
    }

    /// <summary>
    /// Asks BigQuery to cancel the running job, if there is one. The running call then fails with the job's error. As in
    /// other providers, a cancellation that fails raises no exception.
    /// </summary>
    public override void Cancel()
    {
        if (Volatile.Read(ref _isRunning) == 1 && _currentJob is { } job)
            job.TryCancelAsync().GetAwaiter().GetResult();
    }

    /// <inheritdoc/>
    public override int ExecuteNonQuery() => ExecuteNonQueryAsync(CancellationToken.None).GetAwaiter().GetResult();

    /// <summary>Runs the command.</summary>
    /// <returns>The rows changed by an INSERT, UPDATE, DELETE or MERGE, otherwise -1.</returns>
    public override async Task<int> ExecuteNonQueryAsync(CancellationToken cancellationToken)
    {
        var reader = await ExecuteDbDataReaderAsync(CommandBehavior.Default, cancellationToken).ConfigureAwait(false);
        await using (reader.ConfigureAwait(false))
            return reader.RecordsAffected;
    }

    /// <inheritdoc/>
    public override object? ExecuteScalar() => ExecuteScalarAsync(CancellationToken.None).GetAwaiter().GetResult();

    /// <summary>Runs the command and returns the first column of the first row.</summary>
    /// <returns>The value, <see cref="DBNull.Value"/> for NULL, or <see langword="null"/> when there is no row.</returns>
    public override async Task<object?> ExecuteScalarAsync(CancellationToken cancellationToken)
    {
        var reader = await ExecuteDbDataReaderAsync(CommandBehavior.Default, cancellationToken).ConfigureAwait(false);
        await using (reader.ConfigureAwait(false))
        {
            return reader.FieldCount > 0 && await reader.ReadAsync(cancellationToken).ConfigureAwait(false)
                ? reader.GetValue(0)
                : null;
        }
    }

    /// <inheritdoc/>
    protected override DbDataReader ExecuteDbDataReader(CommandBehavior behavior) =>
        ExecuteDbDataReaderAsync(behavior, CancellationToken.None).GetAwaiter().GetResult();

    /// <inheritdoc/>
    protected override async Task<DbDataReader> ExecuteDbDataReaderAsync(CommandBehavior behavior, CancellationToken cancellationToken)
    {
        // Running the statement anyway would execute DML for a caller that only asked for its columns.
        if (behavior.HasFlag(CommandBehavior.SchemaOnly))
            throw new NotSupportedException("CommandBehavior.SchemaOnly is not supported.");

        var job = await RunJobAsync(cancellationToken).ConfigureAwait(false);
        var results = await job.GetQueryResultsAsync(new GetQueryResultsOptions { Timeout = Timeout }, cancellationToken).ConfigureAwait(false);
        return new BQDataReader(results, behavior.HasFlag(CommandBehavior.CloseConnection) ? DbConnection : null);
    }

    /// <summary>Starts the job and waits until it has succeeded.</summary>
    /// <exception cref="Google.GoogleApiException">BigQuery rejected or failed the job.</exception>
    internal async Task<BigQueryJob> RunJobAsync(CancellationToken cancellationToken)
    {
        if (DbConnection is not BQConnection connection)
            throw new InvalidOperationException("The command has no BQConnection.");
        if (string.IsNullOrWhiteSpace(CommandText))
            throw new InvalidOperationException("CommandText is empty.");
        var transaction = GetOpenTransaction();
        var parameters = _parameters.ToBigQueryParameters();
        cancellationToken.ThrowIfCancellationRequested();

        if (Interlocked.Exchange(ref _isRunning, 1) == 1)
            throw new InvalidOperationException("The command is already running; use another BQCommand to run queries in parallel.");
        try
        {
            var client = connection.GetBigQueryClient();
            var info = connection.GetRequiredConnectionInfo();
            // The id is chosen here, so that a job can be cancelled even when the answer to its creation never arrives.
            var reference = client.GetJobReference(info.ProjectId, Guid.NewGuid().ToString("N"), info.Location);
            var options = CreateQueryOptions(info, transaction);
            options.JobId = reference.JobId;
            _currentJob = new RunningJob(client, reference);
            var job = await CompleteJobAsync(_currentJob, parameters, options, cancellationToken).ConfigureAwait(false);
            return job.ThrowOnFatalError();
        }
        finally
        {
            Volatile.Write(ref _isRunning, 0);
        }
    }

    private TimeSpan Timeout => CommandTimeout == 0 ? NoLimit : TimeSpan.FromSeconds(CommandTimeout);

    private BQTransaction? GetOpenTransaction() => DbTransaction switch
    {
        null => null,
        BQTransaction { IsCompleted: true } => throw new InvalidOperationException("The transaction was already committed or rolled back."),
        BQTransaction transaction => transaction,
        _ => throw new InvalidOperationException("The command's transaction is not a BQTransaction.")
    };

    private async Task<BigQueryJob> CompleteJobAsync(
        RunningJob running, IEnumerable<BigQueryParameter> parameters, QueryOptions options, CancellationToken cancellationToken)
    {
        var isCreated = false;
        try
        {
            var job = await CreateJobAsync(running, parameters, options, cancellationToken).ConfigureAwait(false);
            isCreated = true;
            // Only a failure is final here: the statistics, a session's id among them, come with the finished job.
            if (job.Status?.ErrorResult is not null)
                return job;
            var polling = new PollSettings(Expiration.FromTimeout(Timeout), FirstPollDelay, PollDelayMultiplier, MaxPollDelay);
            return await job.PollUntilCompletedAsync(null, polling, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception e) when (isCreated || !IsRejection(e))
        {
            // Nobody will read the result, but the job would go on running, and costing, on the server.
            await running.TryCancelAsync().ConfigureAwait(false);
            if (e is TimeoutException)
                throw new TimeoutException($"The BigQuery job {running.Reference.JobId} did not finish within {CommandTimeout} seconds and was cancelled.", e);
            throw;
        }
    }

    private async Task<BigQueryJob> CreateJobAsync(
        RunningJob running, IEnumerable<BigQueryParameter> parameters, QueryOptions options, CancellationToken cancellationToken)
    {
        try
        {
            return await running.Client.CreateQueryJobAsync(CommandText, parameters, options, cancellationToken).ConfigureAwait(false);
        }
        catch (GoogleApiException e) when (e.HttpStatusCode == HttpStatusCode.Conflict)
        {
            // The id is new, so the job can only be ours: the client library repeats a request whose answer was lost.
            return await running.Client.GetJobAsync(running.Reference, cancellationToken: cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>Whether BigQuery refused to create the job, which leaves nothing to cancel.</summary>
    private static bool IsRejection(Exception e) => e is GoogleApiException { HttpStatusCode: < HttpStatusCode.InternalServerError };

    private QueryOptions CreateQueryOptions(BQConnectionInfo info, BQTransaction? transaction)
    {
        var datasetProjectId = string.IsNullOrEmpty(info.DefaultDatasetProjectId) ? info.ProjectId : info.DefaultDatasetProjectId;
        return new QueryOptions
        {
            JobLocation = info.Location,
            DefaultDataset = string.IsNullOrEmpty(info.DefaultDatasetId)
                ? null
                : new DatasetReference { ProjectId = datasetProjectId, DatasetId = info.DefaultDatasetId },
            ParameterMode = BigQueryParameterMode.Named,
            UseLegacySql = false,
            ConfigurationModifier = query =>
            {
                query.CreateSession = CreateSession;
                var properties = new List<ConnectionProperty>();
                if (transaction is not null)
                    properties.Add(new ConnectionProperty { Key = "session_id", Value = transaction.BigQuerySessionId });
                if (!string.IsNullOrEmpty(info.DefaultDatasetProjectId))
                    properties.Add(new ConnectionProperty { Key = "dataset_project_id", Value = info.DefaultDatasetProjectId });
                query.ConnectionProperties = properties;
            }
        };
    }

    private sealed record RunningJob(BigQueryClient Client, JobReference Reference)
    {
        /// <summary>Best effort: the caller gets the timeout or the cancellation, not the failure to clean up after it.</summary>
        public async Task TryCancelAsync()
        {
            try
            {
                using var timeout = new CancellationTokenSource(CancelRequestTimeout);
                await Client.CancelJobAsync(Reference, cancellationToken: timeout.Token).ConfigureAwait(false);
            }
            catch (Exception)
            {
                // The job may have finished, or never have been created.
            }
        }
    }
}
