using System.Collections;
using System.Data;
using System.Data.Common;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using Google.Apis.Bigquery.v2.Data;
using Google.Cloud.BigQuery.V2;

namespace BigQueryWrapper;

/// <summary>Reads the rows of a query, fetching further pages as needed.</summary>
/// <remarks>
/// Values come back as string, long, double, decimal (NUMERIC and BIGNUMERIC), bool, byte[], <see cref="DateTime"/> (DATE,
/// DATETIME, and TIMESTAMP in UTC) or <see cref="TimeSpan"/> (TIME). JSON, GEOGRAPHY, INTERVAL and RANGE are strings, an
/// ARRAY is a .NET array and a STRUCT a <c>Dictionary&lt;string, object&gt;</c>. NULL is <see cref="DBNull.Value"/>.
/// </remarks>
[SuppressMessage("Naming", "CA1710:Identifiers should have correct suffix", Justification = "The name is part of the public API.")]
public class BQDataReader : DbDataReader
{
    private readonly BigQueryResults _results;
    private readonly IList<TableFieldSchema> _fields;
    private readonly IAsyncEnumerator<BigQueryRow> _rows;
    private readonly DbConnection? _connectionToClose;
    private readonly CancellationTokenSource _cancellation = new();
    private BigQueryRow? _current;
    private bool _isClosed;

    internal BQDataReader(BigQueryResults results, DbConnection? connectionToClose = null)
    {
        _results = results;
        _fields = results.Schema?.Fields ?? [];
        ResultTypes.NormalizeTypeNames(_fields);
        _rows = results.GetRowsAsync().GetAsyncEnumerator(_cancellation.Token);
        _connectionToClose = connectionToClose;
    }

    /// <summary>The number of columns; 0 for a statement that returns none.</summary>
    public override int FieldCount => _fields.Count;

    /// <inheritdoc/>
    public override bool IsClosed => _isClosed;

    /// <summary>The rows changed by an INSERT, UPDATE, DELETE or MERGE, otherwise -1.</summary>
    public override int RecordsAffected => _results.NumDmlAffectedRows is { } rows ? (int)Math.Min(rows, int.MaxValue) : -1;

    /// <inheritdoc/>
    public override bool HasRows => _results.TotalRows > 0;

    /// <summary>Always 0: nested values are returned as arrays and dictionaries, not as nested readers.</summary>
    public override int Depth => 0;

    /// <inheritdoc/>
    public override object this[int ordinal] => GetValue(ordinal);

    /// <inheritdoc/>
    public override object this[string name] => GetValue(GetOrdinal(name));

    /// <summary>Always false: BigQuery returns the result of the last statement of a script only.</summary>
    public override bool NextResult() => false;

    /// <inheritdoc/>
    public override bool Read() => ReadAsync(CancellationToken.None).GetAwaiter().GetResult();

    /// <summary>Moves to the next row. After a cancelled call the reader cannot be read further.</summary>
    public override async Task<bool> ReadAsync(CancellationToken cancellationToken)
    {
        ThrowIfClosed();
        cancellationToken.ThrowIfCancellationRequested();
        // The enumerator takes its token once, when it is created, and not with each call.
        using var registration = cancellationToken.UnsafeRegister(static c => ((CancellationTokenSource)c!).Cancel(), _cancellation);
        _current = await _rows.MoveNextAsync().ConfigureAwait(false) ? _rows.Current : null;
        return _current is not null;
    }

    /// <inheritdoc/>
    public override void Close()
    {
        if (_isClosed)
            return;
        _isClosed = true;
        _current = null;
        _cancellation.Dispose();
        _connectionToClose?.Close();
    }

    /// <inheritdoc/>
    public override string GetName(int ordinal) => GetField(ordinal).Name;

    /// <summary>The column's type as the REST API names it: <c>INTEGER</c>, <c>FLOAT</c>, <c>BOOLEAN</c> and <c>RECORD</c> for INT64, FLOAT64, BOOL and STRUCT.</summary>
    public override string GetDataTypeName(int ordinal) => GetField(ordinal).Type;

    /// <summary>The type <see cref="GetValue"/> returns for the column. Available before the first <see cref="Read"/>.</summary>
    [return: DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicFields | DynamicallyAccessedMemberTypes.PublicProperties)]
    public override Type GetFieldType(int ordinal) => ResultTypes.GetClrType(GetField(ordinal));

    /// <summary>The position of a column: an exact match first, then ignoring case.</summary>
    /// <exception cref="IndexOutOfRangeException">There is no such column.</exception>
    public override int GetOrdinal(string name)
    {
        foreach (var comparison in (ReadOnlySpan<StringComparison>)[StringComparison.Ordinal, StringComparison.OrdinalIgnoreCase])
        {
            for (var i = 0; i < _fields.Count; i++)
            {
                if (string.Equals(_fields[i].Name, name, comparison))
                    return i;
            }
        }
        throw new IndexOutOfRangeException($"There is no column named '{name}'.");
    }

    /// <inheritdoc/>
    public override object GetValue(int ordinal) => ResultTypes.ToClrValue(GetRawValue(ordinal)) ?? DBNull.Value;

    /// <inheritdoc/>
    public override int GetValues(object[] values)
    {
        ArgumentNullException.ThrowIfNull(values);
        var count = Math.Min(values.Length, FieldCount);
        for (var i = 0; i < count; i++)
            values[i] = GetValue(i);
        return count;
    }

    /// <inheritdoc/>
    public override bool IsDBNull(int ordinal) => GetRawValue(ordinal) is null;

    /// <summary>
    /// The value as <typeparamref name="T"/>. On top of the column's own type this converts between number types, and reads
    /// <see cref="DateOnly"/>, <see cref="TimeOnly"/>, <see cref="DateTimeOffset"/>, <see cref="Guid"/>, and
    /// <see cref="BigQueryNumeric"/> and <see cref="BigQueryBigNumeric"/> without loss.
    /// </summary>
    public override T GetFieldValue<T>(int ordinal)
    {
        if (typeof(T) == typeof(object))
            return (T)GetValue(ordinal);

        var raw = GetRawValue(ordinal);
        // Before ToClrValue: a NUMERIC may not fit into a decimal.
        if (raw is T asIs)
            return asIs;
        if (raw is null)
            return Nullable.GetUnderlyingType(typeof(T)) is not null ? default! : throw NullValue(ordinal);

        var value = ResultTypes.ToClrValue(raw)!;
        if (value is T typed)
            return typed;

        var target = Nullable.GetUnderlyingType(typeof(T)) ?? typeof(T);
        object? converted = value switch
        {
            DateTime d when target == typeof(DateOnly) => DateOnly.FromDateTime(d),
            DateTime { Kind: DateTimeKind.Utc } d when target == typeof(DateTimeOffset) => new DateTimeOffset(d),
            TimeSpan t when target == typeof(TimeOnly) => TimeOnly.FromTimeSpan(t),
            string when target == typeof(Guid) => GetGuid(ordinal),
            IConvertible when IsNumber(target) || target == typeof(string) => Convert.ChangeType(value, target, CultureInfo.InvariantCulture),
            _ => null
        };
        return converted is T result
            ? result
            : throw new InvalidCastException($"Column '{GetName(ordinal)}' of type {GetDataTypeName(ordinal)} cannot be read as {typeof(T)}.");
    }

    /// <inheritdoc/>
    public override bool GetBoolean(int ordinal) => Convert.ToBoolean(GetNonNull(ordinal), CultureInfo.InvariantCulture);

    /// <inheritdoc/>
    public override byte GetByte(int ordinal) => Convert.ToByte(GetNonNull(ordinal), CultureInfo.InvariantCulture);

    /// <inheritdoc/>
    public override char GetChar(int ordinal) => Convert.ToChar(GetNonNull(ordinal), CultureInfo.InvariantCulture);

    /// <inheritdoc/>
    public override DateTime GetDateTime(int ordinal) => Convert.ToDateTime(GetNonNull(ordinal), CultureInfo.InvariantCulture);

    /// <inheritdoc/>
    public override decimal GetDecimal(int ordinal) => Convert.ToDecimal(GetNonNull(ordinal), CultureInfo.InvariantCulture);

    /// <inheritdoc/>
    public override double GetDouble(int ordinal) => Convert.ToDouble(GetNonNull(ordinal), CultureInfo.InvariantCulture);

    /// <inheritdoc/>
    public override float GetFloat(int ordinal) => Convert.ToSingle(GetNonNull(ordinal), CultureInfo.InvariantCulture);

    /// <inheritdoc/>
    public override short GetInt16(int ordinal) => Convert.ToInt16(GetNonNull(ordinal), CultureInfo.InvariantCulture);

    /// <inheritdoc/>
    public override int GetInt32(int ordinal) => Convert.ToInt32(GetNonNull(ordinal), CultureInfo.InvariantCulture);

    /// <inheritdoc/>
    public override long GetInt64(int ordinal) => Convert.ToInt64(GetNonNull(ordinal), CultureInfo.InvariantCulture);

    /// <summary>The value as text. BYTES, ARRAY and STRUCT columns have no text form.</summary>
    public override string GetString(int ordinal) => GetNonNull(ordinal) is var value and (IConvertible or IFormattable)
        ? Convert.ToString(value, CultureInfo.InvariantCulture)!
        : throw new InvalidCastException($"Column '{GetName(ordinal)}' of type {GetDataTypeName(ordinal)} cannot be read as text.");

    /// <summary>Reads a GUID stored as a STRING.</summary>
    public override Guid GetGuid(int ordinal) => Guid.TryParse(GetNonNull(ordinal) as string, out var guid)
        ? guid
        : throw new InvalidCastException($"The value of column '{GetName(ordinal)}' is not a GUID.");

    /// <inheritdoc/>
    public override long GetBytes(int ordinal, long dataOffset, byte[]? buffer, int bufferOffset, int length) =>
        GetNonNull(ordinal) is byte[] bytes
            ? CopyChunk(bytes, dataOffset, buffer, bufferOffset, length)
            : throw new InvalidCastException($"Column '{GetName(ordinal)}' is not a BYTES column.");

    /// <inheritdoc/>
    public override long GetChars(int ordinal, long dataOffset, char[]? buffer, int bufferOffset, int length) =>
        GetNonNull(ordinal) is string text
            ? CopyChunk(text.ToCharArray(), dataOffset, buffer, bufferOffset, length)
            : throw new InvalidCastException($"Column '{GetName(ordinal)}' is not a text column.");

    /// <inheritdoc/>
    public override IEnumerator GetEnumerator() => new DbEnumerator(this, closeReader: false);

    /// <summary>Describes the columns, one row each. Needed by <see cref="DataTable.Load(IDataReader)"/> and data adapters.</summary>
    public override DataTable GetSchemaTable()
    {
        var table = new DataTable("SchemaTable") { Locale = CultureInfo.InvariantCulture };
        table.Columns.Add(SchemaTableColumn.ColumnName, typeof(string));
        table.Columns.Add(SchemaTableColumn.ColumnOrdinal, typeof(int));
        table.Columns.Add(SchemaTableColumn.ColumnSize, typeof(int));
        table.Columns.Add(SchemaTableColumn.NumericPrecision, typeof(short));
        table.Columns.Add(SchemaTableColumn.NumericScale, typeof(short));
        table.Columns.Add(SchemaTableColumn.DataType, typeof(Type));
        table.Columns.Add("DataTypeName", typeof(string));
        table.Columns.Add(SchemaTableColumn.AllowDBNull, typeof(bool));
        table.Columns.Add(SchemaTableColumn.IsKey, typeof(bool));
        table.Columns.Add(SchemaTableColumn.IsUnique, typeof(bool));
        table.Columns.Add(SchemaTableOptionalColumn.IsReadOnly, typeof(bool));

        for (var i = 0; i < _fields.Count; i++)
        {
            var field = _fields[i];
            table.Rows.Add(field.Name, i, (int?)field.MaxLength ?? -1,
                (object?)(short?)field.Precision ?? DBNull.Value, (object?)(short?)field.Scale ?? DBNull.Value,
                GetFieldType(i), field.Type, field.Mode != "REQUIRED", false, false, true);
        }
        return table;
    }

    private void ThrowIfClosed()
    {
        if (_isClosed)
            throw new InvalidOperationException("The reader is closed.");
    }

    private TableFieldSchema GetField(int ordinal) => ordinal >= 0 && ordinal < _fields.Count
        ? _fields[ordinal]
        : throw new IndexOutOfRangeException($"There is no column {ordinal}; the result has {_fields.Count}.");

    private object? GetRawValue(int ordinal)
    {
        ThrowIfClosed();
        var field = GetField(ordinal);
        if (_current is null)
            throw new InvalidOperationException("There is no current row: call Read() first and check that it returned true.");
        return ResultTypes.IsKnownToClient(field) ? _current[ordinal] : ResultTypes.ToText(_current.RawRow.F[ordinal].V);
    }

    private object GetNonNull(int ordinal) => ResultTypes.ToClrValue(GetRawValue(ordinal)) ?? throw NullValue(ordinal);

    private InvalidCastException NullValue(int ordinal) => new($"Column '{GetName(ordinal)}' is NULL; check IsDBNull first.");

    private static bool IsNumber(Type type) => Type.GetTypeCode(type) is >= TypeCode.SByte and <= TypeCode.Decimal && !type.IsEnum;

    private static long CopyChunk<T>(T[] source, long offset, T[]? buffer, int bufferOffset, int length)
    {
        if (buffer is null)
            return source.Length;
        var count = Math.Min(length, source.Length - offset);
        if (count <= 0)
            return 0;
        Array.Copy(source, offset, buffer, bufferOffset, count);
        return count;
    }
}
