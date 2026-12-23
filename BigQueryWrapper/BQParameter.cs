using System.Data;
using System.Data.Common;
using System.Diagnostics.CodeAnalysis;
using Google.Cloud.BigQuery.V2;

namespace BigQueryWrapper;

/// <summary>A named query parameter.</summary>
/// <remarks>
/// The BigQuery type comes from <see cref="BigQueryType"/>, else from <see cref="DbType"/>, else from the value. Arrays and
/// lists become BigQuery arrays, for use with <c>IN UNNEST(@ids)</c>.
/// </remarks>
public class BQParameter : DbParameter
{
    private DbType? _dbType;
    private string _name = "";
    private string _sourceColumn = "";

    /// <summary>Creates an empty parameter.</summary>
    public BQParameter()
    {
    }

    /// <summary>Creates a parameter without a value.</summary>
    public BQParameter(string name) => ParameterName = name;

    /// <summary>Creates a parameter whose type is inferred from the value.</summary>
    public BQParameter(string name, object? value) : this(name) => Value = value;

    /// <summary>Creates a parameter with an ADO.NET type.</summary>
    public BQParameter(string name, DbType type, object? value) : this(name, value) => DbType = type;

    /// <summary>Creates a parameter with a BigQuery type, for the ones ADO.NET has no name for (JSON, GEOGRAPHY, BIGNUMERIC).</summary>
    public BQParameter(string name, BigQueryDbType type, object? value) : this(name, value) => BigQueryType = type;

    /// <summary>The name used in the query, with or without the leading <c>@</c>.</summary>
    [AllowNull]
    public override string ParameterName
    {
        get => _name;
        set => _name = value ?? "";
    }

    /// <summary>The value; <see langword="null"/> and <see cref="DBNull.Value"/> both mean NULL, which needs an explicit type.</summary>
    public override object? Value { get; set; }

    /// <summary>The ADO.NET type. Reading it before it is set returns the type inferred from the value.</summary>
    public override DbType DbType
    {
        get => _dbType
            ?? ParameterTypes.ToDbType(BigQueryType ?? ParameterTypes.InferScalarType(Value) ?? BigQueryDbType.String);
        set
        {
            ParameterTypes.ThrowIfUnsupported(value);
            _dbType = value;
        }
    }

    /// <summary>The BigQuery type (for an array, the type of its elements). When set, it wins over <see cref="DbType"/>.</summary>
    public BigQueryDbType? BigQueryType { get; set; }

    /// <summary>Always <see cref="ParameterDirection.Input"/>.</summary>
    public override ParameterDirection Direction
    {
        get => ParameterDirection.Input;
        set
        {
            if (value != ParameterDirection.Input)
                throw new NotSupportedException("BigQuery supports input parameters only.");
        }
    }

    /// <summary>Not used by BigQuery; kept for tools that set it.</summary>
    public override bool IsNullable { get; set; }

    /// <summary>Not used by BigQuery; kept for tools that set it.</summary>
    public override int Size { get; set; }

    /// <inheritdoc/>
    [AllowNull]
    public override string SourceColumn
    {
        get => _sourceColumn;
        set => _sourceColumn = value ?? "";
    }

    /// <inheritdoc/>
    public override bool SourceColumnNullMapping { get; set; }

    /// <summary>Forgets the explicit types, so that the type is inferred from the value again.</summary>
    public override void ResetDbType()
    {
        _dbType = null;
        BigQueryType = null;
    }

    internal static string TrimPrefix(string? name) => name is ['@', .. var rest] ? rest : name ?? "";

    internal BigQueryParameter ToBigQueryParameter()
    {
        var name = TrimPrefix(ParameterName);
        if (name.Length == 0)
            throw new InvalidOperationException("Every parameter needs a ParameterName.");
        try
        {
            return ParameterTypes.CreateParameter(name, Value, BigQueryType, _dbType);
        }
        catch (Exception e) when (e is ArgumentException or OverflowException or NotSupportedException)
        {
            throw new InvalidOperationException($"Parameter '{name}' cannot be sent to BigQuery: {e.Message}", e);
        }
    }
}
