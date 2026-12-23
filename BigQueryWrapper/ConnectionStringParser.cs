using System.Text;

namespace BigQueryWrapper;

/// <summary>
/// Splits <c>key=value;</c> pairs. Unlike <see cref="System.Data.Common.DbConnectionStringBuilder"/> it accepts an
/// unquoted JSON object as a value, which is how a service account key is usually pasted into a connection string.
/// </summary>
internal static class ConnectionStringParser
{
    /// <summary>Keys are case-insensitive; the first occurrence of a key wins.</summary>
    public static Dictionary<string, string> Parse(string text)
    {
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var position = 0;
        while (position < text.Length)
        {
            var equals = text.IndexOf('=', position);
            if (equals < 0)
                break;

            // Text without '=' before a separator is not a pair; skip it.
            var separator = text.IndexOf(';', position, equals - position);
            if (separator >= 0)
            {
                position = separator + 1;
                continue;
            }

            var key = text[position..equals].Trim();
            var value = ReadValue(text, equals + 1, out position);
            if (key.Length > 0)
                values.TryAdd(key, value);
        }
        return values;
    }

    /// <summary>Quotes a value that would otherwise be cut or read differently.</summary>
    public static string Quote(string value) =>
        value.Contains(';') || value.Trim() != value || value.StartsWith('"') || value.StartsWith('\'') || value.StartsWith('{')
            ? $"\"{value.Replace("\"", "\"\"", StringComparison.Ordinal)}\""
            : value;

    private static string ReadValue(string text, int start, out int next)
    {
        while (start < text.Length && char.IsWhiteSpace(text[start]))
            start++;

        if (start < text.Length)
        {
            if (text[start] == '{' && FindJsonEnd(text, start) is { } jsonEnd)
            {
                next = SkipPastSeparator(text, jsonEnd);
                return text[start..jsonEnd];
            }
            if (text[start] is '"' or '\'' && ReadQuoted(text, start, out var quoted) is { } quotedEnd)
            {
                next = SkipPastSeparator(text, quotedEnd);
                return quoted;
            }
        }

        var end = text.IndexOf(';', start);
        if (end < 0)
            end = text.Length;
        next = end + 1;
        return text[start..end].Trim();
    }

    private static int SkipPastSeparator(string text, int position)
    {
        var separator = text.IndexOf(';', position);
        return separator < 0 ? text.Length : separator + 1;
    }

    /// <summary>The index after the brace that closes the object at <paramref name="start"/>, ignoring braces inside strings.</summary>
    private static int? FindJsonEnd(string text, int start)
    {
        var depth = 0;
        var inString = false;
        for (var i = start; i < text.Length; i++)
        {
            var c = text[i];
            if (inString)
            {
                if (c == '\\')
                    i++;
                else if (c == '"')
                    inString = false;
            }
            else if (c == '"')
                inString = true;
            else if (c == '{')
                depth++;
            else if (c == '}' && --depth == 0)
                return i + 1;
        }
        return null;
    }

    /// <summary>Reads a quoted value (a doubled quote stands for one) and returns the index after the closing quote.</summary>
    private static int? ReadQuoted(string text, int start, out string value)
    {
        var quote = text[start];
        var result = new StringBuilder();
        for (var i = start + 1; i < text.Length; i++)
        {
            if (text[i] != quote)
                result.Append(text[i]);
            else if (i + 1 < text.Length && text[i + 1] == quote)
                result.Append(text[i++]);
            else
            {
                value = result.ToString();
                return i + 1;
            }
        }
        value = "";
        return null;
    }
}
