using System.Data;
using System.Data.Common;
using System.Diagnostics.CodeAnalysis;
using Google.Apis.Auth.OAuth2;
using Google.Cloud.BigQuery.V2;

namespace BigQueryWrapper;

/// <summary>An ADO.NET connection to Google BigQuery.</summary>
/// <remarks>
/// BigQuery is a stateless HTTP service: <see cref="Open"/> only changes <see cref="State"/> and does not contact the
/// server, so wrong settings surface with the first command. One HTTP client is kept per connection and released by
/// <see cref="System.ComponentModel.Component.Dispose()"/>.
/// </remarks>
public class BQConnection : DbConnection
{
    private readonly Lock _clientLock = new();
    private BigQueryClient? _client;
    private (string ProjectId, string? Endpoint, GoogleCredential? Credential) _clientSettings;
    private ConnectionState _state = ConnectionState.Closed;
    private bool _disposed;

    /// <summary>Creates a connection without settings; set <see cref="ConnectionString"/> or <see cref="ConnectionInfo"/> before use.</summary>
    public BQConnection()
    {
    }

    /// <summary>Creates a connection from a connection string, see <see cref="BQConnectionInfo.FromConnectionString"/>.</summary>
    public BQConnection(string connectionString) => ConnectionString = connectionString;

    /// <summary>Creates a connection from settings built in code.</summary>
    public BQConnection(BQConnectionInfo connectionInfo) => ConnectionInfo = connectionInfo;

    /// <summary>The settings in use, or <see langword="null"/> when none were given.</summary>
    public BQConnectionInfo? ConnectionInfo { get; set; }

    /// <summary>
    /// The settings as a connection string. The credential is accepted when setting and <b>left out when reading</b>.
    /// </summary>
    [AllowNull]
    public override string ConnectionString
    {
        get => ConnectionInfo?.ToConnectionString() ?? "";
        set => ConnectionInfo = BQConnectionInfo.FromConnectionString(value);
    }

    /// <summary>Seconds a command may run by default (<see cref="BQConnectionInfo.DefaultTimeout"/>); 0 means no limit.</summary>
    public override int ConnectionTimeout => ConnectionInfo?.DefaultTimeout ?? BQConnectionInfo.DefaultTimeoutSeconds;

    /// <inheritdoc/>
    public override ConnectionState State => _state;

    /// <summary>The default dataset, or an empty string.</summary>
    public override string Database => ConnectionInfo?.DefaultDatasetId ?? "";

    /// <summary>The Google Cloud project, or an empty string.</summary>
    public override string DataSource => ConnectionInfo?.ProjectId ?? "";

    /// <summary>The version of the BigQuery REST API in use.</summary>
    public override string ServerVersion => "2.0";

    /// <inheritdoc/>
    protected override DbProviderFactory DbProviderFactory => BQProviderFactory.Instance;

    /// <summary>Marks the connection open. Does not contact the server.</summary>
    /// <exception cref="InvalidOperationException">No connection settings were given.</exception>
    public override void Open()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        GetRequiredConnectionInfo();
        SetState(ConnectionState.Open);
    }

    /// <summary>Marks the connection closed. It can be opened again.</summary>
    public override void Close() => SetState(ConnectionState.Closed);

    /// <summary>Switches the default dataset for the commands that follow.</summary>
    public override void ChangeDatabase(string databaseName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(databaseName);
        ConnectionInfo = GetRequiredConnectionInfo().WithDefaultDataset(databaseName);
    }

    /// <summary>Creates a command on this connection.</summary>
    public new BQCommand CreateCommand() => new(this);

    /// <inheritdoc/>
    protected override DbCommand CreateDbCommand() => CreateCommand();

    /// <inheritdoc/>
    protected override DbTransaction BeginDbTransaction(IsolationLevel isolationLevel) =>
        BeginDbTransactionAsync(isolationLevel, CancellationToken.None).AsTask().GetAwaiter().GetResult();

    /// <inheritdoc/>
    protected override async ValueTask<DbTransaction> BeginDbTransactionAsync(IsolationLevel isolationLevel, CancellationToken cancellationToken)
    {
        if (isolationLevel is IsolationLevel.Serializable or IsolationLevel.Chaos)
            throw new NotSupportedException($"BigQuery transactions use snapshot isolation; {isolationLevel} is not available.");

        // A transaction spans several jobs, which BigQuery ties together with a session.
        var sessionCommand = new BQCommand("SELECT 1", this) { CreateSession = true };
        var job = await sessionCommand.RunJobAsync(cancellationToken).ConfigureAwait(false);
        var sessionId = job.Statistics?.SessionInfo?.SessionId;
        if (string.IsNullOrEmpty(sessionId))
            throw new InvalidOperationException("Failed to initialize BigQuery transaction, no sessionId was returned by BigQuery");

        var transaction = new BQTransaction(this, sessionId);
        await transaction.ExecuteAsync("BEGIN TRANSACTION", cancellationToken).ConfigureAwait(false);
        return transaction;
    }

    internal BQConnectionInfo GetRequiredConnectionInfo() => ConnectionInfo
        ?? throw new InvalidOperationException("The connection has no settings: set ConnectionString or ConnectionInfo first.");

    /// <summary>The client for the current settings, rebuilt only when the project, endpoint or credential changes.</summary>
    internal BigQueryClient GetBigQueryClient()
    {
        var info = GetRequiredConnectionInfo();
        var settings = (info.ProjectId, info.Endpoint, info.Credential);
        lock (_clientLock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_client is not null && _clientSettings == settings)
                return _client;

            _client?.Dispose();
            _client = null;
            _client = BuildClient(info);
            _clientSettings = settings;
            return _client;
        }
    }

    /// <inheritdoc/>
    protected override void Dispose(bool disposing)
    {
        if (disposing && !_disposed)
        {
            Close();
            lock (_clientLock)
            {
                _disposed = true;
                _client?.Dispose();
                _client = null;
            }
        }
        base.Dispose(disposing);
    }

    private static BigQueryClient BuildClient(BQConnectionInfo info)
    {
        if (info.Endpoint is null)
            return BigQueryClient.Create(info.ProjectId, info.Credential);

        return new BigQueryClientBuilder
        {
            ProjectId = info.ProjectId,
            Credential = info.Credential ?? GoogleCredential.FromAccessToken("emulator"),
            BaseUri = info.Endpoint.TrimEnd('/') + "/bigquery/v2/"
        }.Build();
    }

    private void SetState(ConnectionState state)
    {
        if (_state == state)
            return;
        var previous = _state;
        _state = state;
        OnStateChange(new StateChangeEventArgs(previous, state));
    }
}
