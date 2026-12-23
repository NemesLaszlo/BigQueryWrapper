using System.Collections;
using System.Data;
using System.Globalization;
using Google.Cloud.BigQuery.V2;

namespace BigQueryWrapper;

/// <summary>Maps .NET values and <see cref="DbType"/> to BigQuery types.</summary>
internal static class ParameterTypes
{
    private static readonly Dictionary<Type, BigQueryDbType> TypeByClrType = new()
    {
        [typeof(string)] = BigQueryDbType.String,
        [typeof(char)] = BigQueryDbType.String,
        [typeof(Guid)] = BigQueryDbType.String,
        [typeof(bool)] = BigQueryDbType.Bool,
        [typeof(byte)] = BigQueryDbType.Int64,
        [typeof(sbyte)] = BigQueryDbType.Int64,
        [typeof(short)] = BigQueryDbType.Int64,
        [typeof(ushort)] = BigQueryDbType.Int64,
        [typeof(int)] = BigQueryDbType.Int64,
        [typeof(uint)] = BigQueryDbType.Int64,
        [typeof(long)] = BigQueryDbType.Int64,
        [typeof(ulong)] = BigQueryDbType.Int64,
        [typeof(float)] = BigQueryDbType.Float64,
        [typeof(double)] = BigQueryDbType.Float64,
        [typeof(decimal)] = BigQueryDbType.Numeric,
        [typeof(BigQueryNumeric)] = BigQueryDbType.Numeric,
        [typeof(BigQueryBigNumeric)] = BigQueryDbType.BigNumeric,
        [typeof(byte[])] = BigQueryDbType.Bytes,
        [typeof(DateTime)] = BigQueryDbType.DateTime,
        [typeof(DateTimeOffset)] = BigQueryDbType.Timestamp,
        [typeof(DateOnly)] = BigQueryDbType.Date,
        [typeof(TimeOnly)] = BigQueryDbType.Time,
        [typeof(TimeSpan)] = BigQueryDbType.Time,
        [typeof(BigQueryGeography)] = BigQueryDbType.Geography
    };

    private static readonly Dictionary<DbType, BigQueryDbType> TypeByDbType = new()
    {
        [DbType.String] = BigQueryDbType.String,
        [DbType.StringFixedLength] = BigQueryDbType.String,
        [DbType.AnsiString] = BigQueryDbType.String,
        [DbType.AnsiStringFixedLength] = BigQueryDbType.String,
        [DbType.Guid] = BigQueryDbType.String,
        [DbType.Xml] = BigQueryDbType.String,
        [DbType.Boolean] = BigQueryDbType.Bool,
        [DbType.Byte] = BigQueryDbType.Int64,
        [DbType.SByte] = BigQueryDbType.Int64,
        [DbType.Int16] = BigQueryDbType.Int64,
        [DbType.Int32] = BigQueryDbType.Int64,
        [DbType.Int64] = BigQueryDbType.Int64,
        [DbType.UInt16] = BigQueryDbType.Int64,
        [DbType.UInt32] = BigQueryDbType.Int64,
        [DbType.UInt64] = BigQueryDbType.Int64,
        [DbType.Single] = BigQueryDbType.Float64,
        [DbType.Double] = BigQueryDbType.Float64,
        [DbType.Decimal] = BigQueryDbType.Numeric,
        [DbType.Currency] = BigQueryDbType.Numeric,
        [DbType.VarNumeric] = BigQueryDbType.Numeric,
        [DbType.Binary] = BigQueryDbType.Bytes,
        [DbType.Date] = BigQueryDbType.Date,
        [DbType.Time] = BigQueryDbType.Time,
        [DbType.DateTime] = BigQueryDbType.DateTime,
        [DbType.DateTime2] = BigQueryDbType.DateTime,
        [DbType.DateTimeOffset] = BigQueryDbType.Timestamp
    };

    /// <summary>DbType.Object is accepted and means "infer from the value".</summary>
    public static void ThrowIfUnsupported(DbType type)
    {
        if (type != DbType.Object && !TypeByDbType.ContainsKey(type))
            throw new NotSupportedException($"DbType.{type} has no BigQuery equivalent.");
    }

    public static DbType ToDbType(BigQueryDbType type) => type switch
    {
        BigQueryDbType.Int64 => DbType.Int64,
        BigQueryDbType.Float64 => DbType.Double,
        BigQueryDbType.Bool => DbType.Boolean,
        BigQueryDbType.Bytes => DbType.Binary,
        BigQueryDbType.Numeric or BigQueryDbType.BigNumeric => DbType.Decimal,
        BigQueryDbType.Date => DbType.Date,
        BigQueryDbType.Time => DbType.Time,
        BigQueryDbType.DateTime => DbType.DateTime,
        BigQueryDbType.Timestamp => DbType.DateTimeOffset,
        BigQueryDbType.String or BigQueryDbType.Json or BigQueryDbType.Geography => DbType.String,
        _ => DbType.Object
    };

    /// <summary>The type of a value, or of its elements for an array; null when it has none or is not supported.</summary>
    public static BigQueryDbType? InferScalarType(object? value)
    {
        if (value is null or DBNull)
            return null;
        return InferFromClrType(GetElementType(value.GetType()) ?? value.GetType());
    }

    public static BigQueryParameter CreateParameter(string name, object? value, BigQueryDbType? explicitType, DbType? dbType)
    {
        if (value is DBNull)
            value = null;

        var requested = explicitType
            ?? (dbType is { } d && TypeByDbType.TryGetValue(d, out var mapped) ? mapped : InferScalarType(value));
        if (requested is not { } type)
        {
            throw new ArgumentException(value is null
                ? "a NULL value needs an explicit DbType or BigQueryType."
                : $"values of type {value.GetType()} are not supported.");
        }

        if (value is not null && GetElementType(value.GetType()) is not null)
        {
            var (elementType, array) = ConvertArray((IEnumerable)value, type, isExact: explicitType is not null);
            return new BigQueryParameter(name, BigQueryDbType.Array, array) { ArrayElementType = elementType };
        }

        type = explicitType ?? RefineNumericType(type, value);
        return new BigQueryParameter(name, type, ConvertScalar(value, type));
    }

    private static (BigQueryDbType Type, Array Values) ConvertArray(IEnumerable source, BigQueryDbType type, bool isExact)
    {
        var items = source.Cast<object?>().ToList();
        if (items.Exists(i => i is null or DBNull))
            throw new ArgumentException("BigQuery arrays cannot contain NULL.");

        if (!isExact)
        {
            // One element that needs BIGNUMERIC or FLOAT64 decides for the whole array: an array has a single type.
            type = items.Select(i => RefineNumericType(type, i)).Where(t => t != type).FirstOrDefault(type);
        }

        var converted = items.ConvertAll(i => ConvertScalar(i, type)!);
        // The client library wants a typed list, also when it is empty.
        var array = Array.CreateInstance(converted.FirstOrDefault()?.GetType() ?? typeof(string), converted.Count);
        for (var i = 0; i < converted.Count; i++)
            array.SetValue(converted[i], i);
        return (type, array);
    }

    /// <summary>
    /// NUMERIC holds 9 decimal places, so a decimal with more becomes BIGNUMERIC instead of being rounded. A double keeps
    /// FLOAT64 even when the caller asked for DbType.Decimal, since it may not have an exact decimal form.
    /// </summary>
    private static BigQueryDbType RefineNumericType(BigQueryDbType type, object? value)
    {
        if (type != BigQueryDbType.Numeric)
            return type;
        return value switch
        {
            float or double => BigQueryDbType.Float64,
            decimal d when decimal.Round(d, 9) != d => BigQueryDbType.BigNumeric,
            BigQueryBigNumeric => BigQueryDbType.BigNumeric,
            _ => type
        };
    }

    /// <summary>Converts to a type the client library accepts. A value that does not fit is passed on for the library to reject.</summary>
    private static object? ConvertScalar(object? value, BigQueryDbType type)
    {
        if (value is Enum && type != BigQueryDbType.String)
            value = Convert.ChangeType(value, Enum.GetUnderlyingType(value.GetType()), CultureInfo.InvariantCulture);

        return (type, value) switch
        {
            (_, null) => null,
            (BigQueryDbType.String, Guid or char or Enum) => value.ToString(),
            (BigQueryDbType.Int64, byte or sbyte) => Convert.ToInt64(value, CultureInfo.InvariantCulture),
            (BigQueryDbType.Int64, ulong u) => checked((long)u),
            (BigQueryDbType.Float64, byte or sbyte or decimal) => Convert.ToDouble(value, CultureInfo.InvariantCulture),
            (BigQueryDbType.Numeric, decimal or byte or sbyte or short or ushort or int or uint or long or ulong) =>
                BigQueryNumeric.FromDecimal(Convert.ToDecimal(value, CultureInfo.InvariantCulture), LossOfPrecisionHandling.Throw),
            (BigQueryDbType.BigNumeric, decimal or byte or sbyte or short or ushort or int or uint or long or ulong) =>
                BigQueryBigNumeric.Parse(Convert.ToString(value, CultureInfo.InvariantCulture)!),
            (BigQueryDbType.BigNumeric, BigQueryNumeric n) => BigQueryBigNumeric.Parse(n.ToString()),
            (BigQueryDbType.Date or BigQueryDbType.DateTime, DateOnly d) => d.ToDateTime(TimeOnly.MinValue),
            (BigQueryDbType.Time, TimeOnly t) => t.ToTimeSpan(),
            // The client library would send 25:00 as 01:00, and -2:00 as 22:00.
            (BigQueryDbType.Time, TimeSpan t) when t < TimeSpan.Zero || t >= TimeSpan.FromDays(1) =>
                throw new OverflowException($"{t} is not a time of day, which BigQuery's TIME is."),
            (BigQueryDbType.Timestamp, DateTime { Kind: DateTimeKind.Local } local) => local.ToUniversalTime(),
            _ => value
        };
    }

    private static BigQueryDbType? InferFromClrType(Type type)
    {
        type = Nullable.GetUnderlyingType(type) ?? type;
        if (type.IsEnum)
            return BigQueryDbType.Int64;
        return TypeByClrType.TryGetValue(type, out var result) ? result : null;
    }

    /// <summary>The element type of an array or list; null for a scalar, which includes string and byte[].</summary>
    private static Type? GetElementType(Type type)
    {
        if (type == typeof(string) || type == typeof(byte[]))
            return null;
        return type.GetInterfaces().Append(type)
            .FirstOrDefault(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IEnumerable<>))
            ?.GetGenericArguments()[0];
    }
}
