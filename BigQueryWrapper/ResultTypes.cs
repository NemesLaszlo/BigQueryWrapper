using Google.Apis.Bigquery.v2.Data;
using Google.Cloud.BigQuery.V2;
using Newtonsoft.Json.Linq;

namespace BigQueryWrapper;

/// <summary>Maps BigQuery result columns to .NET types.</summary>
internal static class ResultTypes
{
    /// <summary>Whether the client library can convert the column. INTERVAL and RANGE it cannot; they are read as text.</summary>
    public static bool IsKnownToClient(TableFieldSchema field) => GetScalarType(field.Type) is not null || IsStruct(field);

    /// <summary>
    /// Replaces the GoogleSQL names some BigQuery-compatible services report with the ones the REST API uses, which are
    /// the only ones the client library knows.
    /// </summary>
    public static void NormalizeTypeNames(IList<TableFieldSchema> fields)
    {
        foreach (var field in fields)
        {
            field.Type = field.Type switch
            {
                "INT64" => "INTEGER",
                "FLOAT64" => "FLOAT",
                "BOOL" => "BOOLEAN",
                "STRUCT" => "RECORD",
                _ => field.Type
            };
            NormalizeTypeNames(field.Fields ?? []);
        }
    }

    public static Type GetClrType(TableFieldSchema field)
    {
        var type = IsStruct(field) ? typeof(Dictionary<string, object>) : GetScalarType(field.Type);
        type ??= typeof(string);
        return field.Mode == "REPEATED" ? type.MakeArrayType() : type;
    }

    /// <summary>A raw REST value as text: a string, or a string[] for an ARRAY, whose elements arrive as {"v": ...}.</summary>
    public static object? ToText(object? raw) => raw is JArray items
        ? items.Select(item => item["v"]?.ToString()).ToArray()
        : raw?.ToString();

    /// <summary>Replaces the client library's own number and geography types with standard ones.</summary>
    public static object? ToClrValue(object? value) => value switch
    {
        BigQueryNumeric n => ToDecimal(n),
        BigQueryBigNumeric n => ToDecimal(n),
        BigQueryGeography g => g.Text,
        BigQueryNumeric[] items => Array.ConvertAll(items, ToDecimal),
        BigQueryBigNumeric[] items => Array.ConvertAll(items, ToDecimal),
        BigQueryGeography[] items => Array.ConvertAll(items, g => g.Text),
        _ => value
    };

    // Decimal places beyond the 28-29 digits of a decimal are dropped; a number that is too large throws.
    private static decimal ToDecimal(BigQueryNumeric value) => value.ToDecimal(LossOfPrecisionHandling.Truncate);

    private static decimal ToDecimal(BigQueryBigNumeric value) => value.ToDecimal(LossOfPrecisionHandling.Truncate);

    private static bool IsStruct(TableFieldSchema field) => field.Type == "RECORD";

    private static Type? GetScalarType(string type) => type switch
    {
        "STRING" or "JSON" or "GEOGRAPHY" => typeof(string),
        "INTEGER" => typeof(long),
        "FLOAT" => typeof(double),
        "NUMERIC" or "BIGNUMERIC" => typeof(decimal),
        "BOOLEAN" => typeof(bool),
        "BYTES" => typeof(byte[]),
        "TIMESTAMP" or "DATE" or "DATETIME" => typeof(DateTime),
        "TIME" => typeof(TimeSpan),
        _ => null
    };
}
