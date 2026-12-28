using System.Globalization;
using System.Text;
using DotSchema.Core.Changes;

namespace DotSchema.Dialects.Sql;

/// <summary>
/// Shared SQL formatting and parsing helpers for dialect SQL generators.
/// </summary>
internal static class SqlDialectHelpers
{
    public static string EscapeStringLiteral(string value) =>
        value.IndexOf('\'') < 0 ? value : value.Replace("'", "''", StringComparison.Ordinal);

    public static string QuoteStringLiteral(string value) =>
        value.IndexOf('\'') < 0 ? string.Concat("'", value, "'") : string.Concat("'", value.Replace("'", "''", StringComparison.Ordinal), "'");

    public static string FormatNumber(object value) => value switch
    {
        byte b => b.ToString(CultureInfo.InvariantCulture),
        sbyte sb => sb.ToString(CultureInfo.InvariantCulture),
        short s => s.ToString(CultureInfo.InvariantCulture),
        ushort us => us.ToString(CultureInfo.InvariantCulture),
        int i => i.ToString(CultureInfo.InvariantCulture),
        uint ui => ui.ToString(CultureInfo.InvariantCulture),
        long l => l.ToString(CultureInfo.InvariantCulture),
        ulong ul => ul.ToString(CultureInfo.InvariantCulture),
        float f => f.ToString("G", CultureInfo.InvariantCulture),
        double d => d.ToString("G", CultureInfo.InvariantCulture),
        decimal m => m.ToString(CultureInfo.InvariantCulture),
        _ => Convert.ToString(value, CultureInfo.InvariantCulture) ?? "0"
    };

    public static string ToHexString(byte[] bytes) => Convert.ToHexString(bytes);

    public static IReadOnlyList<string> SplitColumnList(string? columnNames)
    {
        if (string.IsNullOrWhiteSpace(columnNames))
        {
            return [];
        }

        var parts = columnNames.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return parts;
    }

    public static (string? SchemaName, string? TableName, string ColumnName) ParseReferences(string references)
    {
        var trimmed = references.Trim();
        var openParen = trimmed.IndexOf('(');
        var closeParen = trimmed.LastIndexOf(')');
        if (openParen < 0 || closeParen <= openParen)
        {
            return (null, null, trimmed);
        }

        var tablePart = trimmed[..openParen].Trim();
        var columnPart = trimmed[(openParen + 1)..closeParen].Trim();
        var dot = tablePart.LastIndexOf('.');
        if (dot >= 0)
        {
            return (tablePart[..dot].Trim(), tablePart[(dot + 1)..].Trim(), columnPart);
        }

        return (null, tablePart, columnPart);
    }

    public static bool IsNullOrFunctionToken(string raw)
    {
        var trimmed = raw.Trim();
        return trimmed.Equals("NULL", StringComparison.OrdinalIgnoreCase) ||
               trimmed.Equals("CURRENT_TIMESTAMP", StringComparison.OrdinalIgnoreCase) ||
               trimmed.Equals("CURRENT_DATE", StringComparison.OrdinalIgnoreCase) ||
               trimmed.Equals("CURRENT_TIME", StringComparison.OrdinalIgnoreCase) ||
               trimmed.Equals("SYSDATE", StringComparison.OrdinalIgnoreCase) ||
               trimmed.Equals("SYSTIMESTAMP", StringComparison.OrdinalIgnoreCase) ||
               trimmed.Equals("GETDATE()", StringComparison.OrdinalIgnoreCase) ||
               trimmed.Equals("SYSDATETIME()", StringComparison.OrdinalIgnoreCase) ||
               trimmed.Equals("NOW()", StringComparison.OrdinalIgnoreCase) ||
               trimmed.Equals("GETUTCDATE()", StringComparison.OrdinalIgnoreCase) ||
               trimmed.Equals("CURRENT_TIMESTAMP()", StringComparison.OrdinalIgnoreCase) ||
               trimmed.Equals("uuid_generate_v4()", StringComparison.OrdinalIgnoreCase) ||
               trimmed.Equals("gen_random_uuid()", StringComparison.OrdinalIgnoreCase) ||
               trimmed.Equals("NEWID()", StringComparison.OrdinalIgnoreCase);
    }

    public static string NormalizeDateTimeString(string value)
    {
        var trimmed = value.Trim();
        if (DateTimeOffset.TryParse(trimmed, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var dto))
        {
            if (trimmed.Contains(':', StringComparison.Ordinal))
            {
                return dto.Millisecond > 0
                    ? dto.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture)
                    : dto.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
            }

            return dto.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        }

        return trimmed;
    }

    public static string FormatCsvRow(IReadOnlyList<string> values)
    {
        var sb = new StringBuilder();
        for (var i = 0; i < values.Count; i++)
        {
            if (i > 0)
            {
                sb.Append(',');
            }

            var value = values[i] ?? string.Empty;
            if (value.Contains(',', StringComparison.Ordinal) ||
                value.Contains('"', StringComparison.Ordinal) ||
                value.Contains('\n', StringComparison.Ordinal) ||
                value.Contains('\r', StringComparison.Ordinal))
            {
                sb.Append('"');
                sb.Append(value.Replace("\"", "\"\"", StringComparison.Ordinal));
                sb.Append('"');
            }
            else
            {
                sb.Append(value);
            }
        }

        return sb.ToString();
    }

    public static string? StripOptionalParentheses(string value)
    {
        var trimmed = value.Trim();
        while (trimmed.Length >= 2 && trimmed[0] == '(' && trimmed[^1] == ')')
        {
            var depth = 0;
            var wrapsAll = true;
            for (var i = 0; i < trimmed.Length - 1; i++)
            {
                if (trimmed[i] == '(')
                {
                    depth++;
                }
                else if (trimmed[i] == ')')
                {
                    depth--;
                    if (depth == 0)
                    {
                        wrapsAll = false;
                        break;
                    }
                }
            }

            if (!wrapsAll)
            {
                break;
            }

            trimmed = trimmed[1..^1].Trim();
        }

        return trimmed;
    }

    public static (string BaseType, string? LengthArgs, bool IsWithTimeZone, bool IsUnsigned) ParseDataType(string genericType)
    {
        var normalized = genericType.Trim();
        var isWithTimeZone = false;
        var isUnsigned = false;

        if (normalized.EndsWith(" UNSIGNED", StringComparison.OrdinalIgnoreCase))
        {
            isUnsigned = true;
            normalized = normalized[..^" UNSIGNED".Length].Trim();
        }

        if (normalized.EndsWith(" WITH TIME ZONE", StringComparison.OrdinalIgnoreCase))
        {
            isWithTimeZone = true;
            normalized = normalized[..^" WITH TIME ZONE".Length].Trim();
        }
        else if (normalized.EndsWith(" WITHOUT TIME ZONE", StringComparison.OrdinalIgnoreCase))
        {
            normalized = normalized[..^" WITHOUT TIME ZONE".Length].Trim();
        }

        // Handle "java.sql.Types.VARCHAR(255)" prefix if present.
        if (normalized.StartsWith("java.sql.Types.", StringComparison.OrdinalIgnoreCase))
        {
            normalized = normalized["java.sql.Types.".Length..];
        }

        // Handle "(n) WITH TIME ZONE" or standard "TYPE(args)".
        string baseType;
        string? lengthArgs = null;
        var parenIdx = normalized.IndexOf('(');
        if (parenIdx >= 0)
        {
            var closeIdx = normalized.LastIndexOf(')');
            baseType = normalized[..parenIdx].Trim();
            if (closeIdx > parenIdx)
            {
                lengthArgs = normalized[(parenIdx + 1)..closeIdx].Trim();
            }
        }
        else
        {
            baseType = normalized;
        }

        // Collapse internal whitespace in multi-word types like "CHARACTER  VARYING".
        var upper = CollapseWhitespace(baseType).ToUpperInvariant();
        return (upper, lengthArgs, isWithTimeZone, isUnsigned);
    }

    private static string CollapseWhitespace(string input)
    {
        var sb = new StringBuilder(input.Length);
        var prevSpace = false;
        foreach (var ch in input)
        {
            if (char.IsWhiteSpace(ch))
            {
                if (!prevSpace && sb.Length > 0)
                {
                    sb.Append(' ');
                    prevSpace = true;
                }
            }
            else
            {
                sb.Append(ch);
                prevSpace = false;
            }
        }

        return sb.ToString().Trim();
    }

    public static string? ExtractFirstLengthArg(string? args)
    {
        if (string.IsNullOrWhiteSpace(args))
        {
            return null;
        }

        var comma = args.IndexOf(',');
        return comma >= 0 ? args[..comma].Trim() : args.Trim();
    }

    public static bool HasDefaultValue(ColumnConfig col) =>
        col.DefaultValue is not null ||
        col.DefaultValueNumeric is not null ||
        col.DefaultValueBoolean.HasValue ||
        col.DefaultValueDate is not null ||
        col.DefaultValueComputed is not null ||
        col.DefaultValueSequenceNext is not null;

    public static bool HasValue(ColumnConfig col) =>
        col.Value is not null ||
        col.ValueNumeric is not null ||
        col.ValueBoolean.HasValue ||
        col.ValueDate is not null ||
        col.ValueComputed is not null ||
        col.ValueSequenceNext is not null ||
        col.ValueSequenceCurrent is not null ||
        col.ValueBlobFile is not null ||
        col.ValueClobFile is not null;
}
