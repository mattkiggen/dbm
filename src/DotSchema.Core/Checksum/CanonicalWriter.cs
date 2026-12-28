using System.Globalization;
using System.Text;

namespace DotSchema.Core.Checksum;

/// <summary>
/// Deterministic, zero-reflection canonical writer used to produce stable checksums
/// across all Liquibase change types in Native AOT builds.
/// </summary>
public sealed class CanonicalWriter
{
    private readonly StringBuilder _sb = new(256);

    public void BeginObject(string typeName)
    {
        _sb.Append(typeName).Append('{');
    }

    public void EndObject()
    {
        _sb.Append('}');
    }

    public void Field(string name, string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return;
        }

        _sb.Append(name).Append('=');
        WriteNormalizedString(value);
        _sb.Append(';');
    }

    public void FieldNormalizedSql(string name, string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return;
        }

        _sb.Append(name).Append('=');
        var normalized = NormalizeSql(value);
        WriteNormalizedString(normalized);
        _sb.Append(';');
    }

    public void Field(string name, bool? value)
    {
        if (!value.HasValue)
        {
            return;
        }

        _sb.Append(name).Append('=').Append(value.Value ? "true" : "false").Append(';');
    }

    public void Field(string name, bool value, bool defaultValue = false)
    {
        if (value == defaultValue)
        {
            return;
        }

        _sb.Append(name).Append('=').Append(value ? "true" : "false").Append(';');
    }

    public void Field(string name, int? value)
    {
        if (!value.HasValue)
        {
            return;
        }

        _sb.Append(name).Append('=').Append(value.Value.ToString(CultureInfo.InvariantCulture)).Append(';');
    }

    public void Field(string name, long? value)
    {
        if (!value.HasValue)
        {
            return;
        }

        _sb.Append(name).Append('=').Append(value.Value.ToString(CultureInfo.InvariantCulture)).Append(';');
    }

    public void Field<T>(string name, IReadOnlyList<T>? items, Action<CanonicalWriter, T> writeItem)
    {
        if (items is null || items.Count == 0)
        {
            return;
        }

        _sb.Append(name).Append("=[");
        for (var i = 0; i < items.Count; i++)
        {
            if (i > 0)
            {
                _sb.Append(',');
            }

            writeItem(this, items[i]);
        }

        _sb.Append("];");
    }

    public void Field(string name, IReadOnlyList<string>? items)
    {
        if (items is null || items.Count == 0)
        {
            return;
        }

        _sb.Append(name).Append("=[");
        for (var i = 0; i < items.Count; i++)
        {
            if (i > 0)
            {
                _sb.Append(',');
            }

            WriteNormalizedString(items[i]);
        }

        _sb.Append("];");
    }

    public void Field(string name, IReadOnlyDictionary<string, string>? map)
    {
        if (map is null || map.Count == 0)
        {
            return;
        }

        var keys = new List<string>(map.Keys);
        keys.Sort(StringComparer.Ordinal);

        _sb.Append(name).Append("={");
        for (var i = 0; i < keys.Count; i++)
        {
            if (i > 0)
            {
                _sb.Append(',');
            }

            WriteNormalizedString(keys[i]);
            _sb.Append(':');
            WriteNormalizedString(map[keys[i]]);
        }

        _sb.Append("};");
    }

    public void WriteRaw(string text)
    {
        _sb.Append(text);
    }

    public static string NormalizeLineEndings(string input)
    {
        if (input.IndexOf('\r') < 0)
        {
            return input;
        }

        return input.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
    }

    public static string NormalizeSql(string sql)
    {
        return NormalizeLineEndings(sql).Trim();
    }

    private void WriteNormalizedString(string value)
    {
        var normalized = NormalizeLineEndings(value);
        _sb.Append('"');
        foreach (var ch in normalized)
        {
            switch (ch)
            {
                case '\\':
                    _sb.Append("\\\\");
                    break;
                case '"':
                    _sb.Append("\\\"");
                    break;
                case '\n':
                    _sb.Append("\\n");
                    break;
                case '\t':
                    _sb.Append("\\t");
                    break;
                default:
                    _sb.Append(ch);
                    break;
            }
        }

        _sb.Append('"');
    }

    public override string ToString() => _sb.ToString();
}
