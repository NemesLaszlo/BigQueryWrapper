using System.Data;
using System.Data.Common;

namespace BigQueryWrapper;

/// <summary>
/// A multi-statement BigQuery transaction, held open by a BigQuery session. Disposing it without a commit rolls it back.
/// </summary>
/// <remarks>BigQuery allows DML and queries in a transaction, and DDL only on temporary objects.</remarks>
public class BQTransaction : DbTransaction
{
    private static readonly TimeSpan DisposeTimeout = TimeSpan.FromSeconds(30);

    private readonly BQConnection _connection;
    private bool _disposed;

    internal BQTransaction(BQConnection connection, string sessionId)
    {
        _connection = connection;
        BigQuerySessionId = sessionId;
    }

    /// <summary>The BigQuery session that carries the transaction.</summary>
    public string BigQuerySessionId { get; }

    /// <summary>Always <see cref="IsolationLevel.Snapshot"/>, the only level BigQuery offers.</summary>
    public override IsolationLevel IsolationLevel => IsolationLevel.Snapshot;

    /// <inheritdoc/>
    protected override DbConnection DbConnection => _connection;

    /// <summary>Whether the transaction was committed or rolled back.</summary>
    internal bool IsCompleted { get; private set; }

    /// <inheritdoc/>
    public override void Commit() => CommitAsync().GetAwaiter().GetResult();

    /// <inheritdoc/>
    public override Task CommitAsync(CancellationToken cancellationToken = default) => CompleteAsync("COMMIT TRANSACTION", cancellationToken);

    /// <inheritdoc/>
    public override void Rollback() => RollbackAsync().GetAwaiter().GetResult();

    /// <inheritdoc/>
    public override Task RollbackAsync(CancellationToken cancellationToken = default) => CompleteAsync("ROLLBACK TRANSACTION", cancellationToken);

    /// <summary>Rolls the transaction back if it is still open.</summary>
    public override async ValueTask DisposeAsync()
    {
        await RollbackIfOpenAsync().ConfigureAwait(false);
        await base.DisposeAsync().ConfigureAwait(false);
        GC.SuppressFinalize(this);
    }

    internal async Task ExecuteAsync(string statement, CancellationToken cancellationToken)
    {
        using var command = new BQCommand(statement, _connection, this);
        await command.RunJobAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Rolls the transaction back if it is still open.</summary>
    protected override void Dispose(bool disposing)
    {
        if (disposing)
            RollbackIfOpenAsync().GetAwaiter().GetResult();
        base.Dispose(disposing);
    }

    private async Task CompleteAsync(string statement, CancellationToken cancellationToken)
    {
        await ExecuteAsync(statement, cancellationToken).ConfigureAwait(false);
        IsCompleted = true;
    }

    private async Task RollbackIfOpenAsync()
    {
        if (IsCompleted || _disposed)
            return;
        _disposed = true;
        try
        {
            using var timeout = new CancellationTokenSource(DisposeTimeout);
            await RollbackAsync(timeout.Token).ConfigureAwait(false);
        }
        catch (Exception)
        {
            // Dispose must not hide the exception that is usually on its way. BigQuery drops the open transaction itself
            // when the session ends.
        }
    }
}
