using System.Data.Common;

namespace BigQueryWrapper;

/// <summary>Creates the provider's objects for code written against <see cref="DbProviderFactory"/>.</summary>
public sealed class BQProviderFactory : DbProviderFactory
{
    /// <summary>The factory; register it with <c>DbProviderFactories.RegisterFactory("BigQueryWrapper", BQProviderFactory.Instance)</c>.</summary>
    public static readonly BQProviderFactory Instance = new();

    private BQProviderFactory()
    {
    }

    /// <inheritdoc/>
    public override DbConnection CreateConnection() => new BQConnection();

    /// <inheritdoc/>
    public override DbCommand CreateCommand() => new BQCommand();

    /// <inheritdoc/>
    public override DbParameter CreateParameter() => new BQParameter();
}
