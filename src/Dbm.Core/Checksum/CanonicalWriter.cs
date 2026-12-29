using System.Globalization;
using System.Text;

namespace Dbm.Core.Checksum;

/// <summary>
/// Zero-reflection serializer matching Liquibase's <c>StringChangeLogSerializer</c> v9 format
/// (4-space indentation, ordinal-sorted fields, exact bracket/brace/comma layout).
/// </summary>
public sealed class CanonicalWriter
{
    [ThreadStatic]
    private static CanonicalWriter? t_cached;

    private static readonly string[] IndentCache =
    [
        "",
        "    ",
        "        ",
        "            ",
        "                ",
        "                    ",
        "                        ",
        "                            ",
        "                                "
    ];

    private sealed class ObjectFrame
    {
        public string? TypeName;
        public int Depth;
        public readonly List<string> Lines = new(8);
    }

    private readonly Stack<ObjectFrame> _frames = new(8);
    private string _lastResult = string.Empty;
    private readonly StringBuilder _sb = new(256);

    internal static CanonicalWriter Rent()
    {
        var writer = t_cached;
        if (writer is not null)
        {
            t_cached = null;
            writer.Reset();
            return writer;
        }

        return new CanonicalWriter();
    }

    internal static void Return(CanonicalWriter writer)
    {
        writer.Reset();
        t_cached ??= writer;
    }

    internal void Reset()
    {
        _frames.Clear();
        _sb.Clear();
        _lastResult = string.Empty;
    }

    public void BeginObject(string typeName)
    {
        var depth = _frames.Count + 1;
        _frames.Push(new ObjectFrame
        {
            TypeName = _frames.Count == 0 ? typeName : null,
            Depth = depth
        });
    }

    public void EndObject()
    {
        var frame = _frames.Pop();
        var serialized = FormatFrame(frame);
        if (_frames.Count == 0)
        {
            _lastResult = serialized;
        }
        else
        {
            var parent = _frames.Peek();
            parent.Lines.Add(string.Concat(Indent(parent.Depth), serialized));
        }
    }

    public void Field(string name, string? value)
    {
        if (value is null || _frames.Count == 0)
        {
            return;
        }

        var frame = _frames.Peek();
        frame.Lines.Add(string.Concat(Indent(frame.Depth), name, "=\"", value, "\""));
    }

    public void FieldNormalizedSql(string name, string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return;
        }

        Field(name, NormalizeLineEndings(value));
    }

    public void Field(string name, bool? value)
    {
        if (!value.HasValue)
        {
            return;
        }

        Field(name, value.Value ? "true" : "false");
    }

    public void Field(string name, bool value, bool defaultValue = false)
    {
        if (value == defaultValue)
        {
            return;
        }

        Field(name, value ? "true" : "false");
    }

    public void FieldAlways(string name, bool value)
    {
        Field(name, value ? "true" : "false");
    }

    public void Field(string name, int? value)
    {
        if (!value.HasValue)
        {
            return;
        }

        Field(name, value.Value.ToString(CultureInfo.InvariantCulture));
    }

    public void Field(string name, long? value)
    {
        if (!value.HasValue)
        {
            return;
        }

        Field(name, value.Value.ToString(CultureInfo.InvariantCulture));
    }

    public void Field<T>(string name, IReadOnlyList<T>? items, Action<CanonicalWriter, T> writeItem)
    {
        if (items is null || items.Count == 0 || _frames.Count == 0)
        {
            return;
        }

        var parent = _frames.Peek();
        var itemDepth = parent.Depth + 1;
        var itemIndent = Indent(itemDepth);

        var sb = new StringBuilder(128);
        sb.Append(Indent(parent.Depth)).Append(name).Append("=[\n");
        for (var i = 0; i < items.Count; i++)
        {
            var itemFrame = new ObjectFrame { TypeName = null, Depth = itemDepth };
            _frames.Push(itemFrame);
            writeItem(this, items[i]);
            var childSerialized = itemFrame.Lines.Count == 1
                ? itemFrame.Lines[0]
                : FormatFrame(itemFrame);
            _frames.Pop();

            sb.Append(childSerialized);
            if (i + 1 < items.Count)
            {
                sb.Append(',');
            }

            sb.Append('\n');
        }

        sb.Append(Indent(parent.Depth)).Append(']');
        parent.Lines.Add(sb.ToString());
    }

    public void Field(string name, IReadOnlyList<string>? items)
    {
        if (items is null || items.Count == 0 || _frames.Count == 0)
        {
            return;
        }

        var parent = _frames.Peek();
        var itemIndent = Indent(parent.Depth + 1);
        var sb = new StringBuilder(64);
        sb.Append(Indent(parent.Depth)).Append(name).Append("=[\n");
        for (var i = 0; i < items.Count; i++)
        {
            sb.Append(itemIndent).Append(items[i]);
            if (i + 1 < items.Count)
            {
                sb.Append(',');
            }

            sb.Append('\n');
        }

        sb.Append(Indent(parent.Depth)).Append(']');
        parent.Lines.Add(sb.ToString());
    }

    public void Field(string name, IReadOnlyDictionary<string, string>? map)
    {
        if (map is null || map.Count == 0 || _frames.Count == 0)
        {
            return;
        }

        var keys = new List<string>(map.Keys);
        keys.Sort(StringComparer.Ordinal);

        var parent = _frames.Peek();
        var entryIndent = Indent(parent.Depth + 1);
        var sb = new StringBuilder(64);
        sb.Append(Indent(parent.Depth)).Append(name).Append("={\n");
        for (var i = 0; i < keys.Count; i++)
        {
            var k = keys[i];
            sb.Append(entryIndent).Append(k).Append("=\"").Append(map[k]).Append('"');
            if (i + 1 < keys.Count)
            {
                sb.Append(',');
            }

            sb.Append('\n');
        }

        sb.Append(Indent(parent.Depth)).Append('}');
        parent.Lines.Add(sb.ToString());
    }

    public void WriteRaw(string raw)
    {
        _sb.Append(raw);
    }

    public override string ToString() => _lastResult.Length > 0 ? _lastResult : _sb.ToString();

    private static string FormatFrame(ObjectFrame frame)
    {
        if (frame.Lines.Count == 0)
        {
            return frame.TypeName is not null ? frame.TypeName + ":[]" : "[]";
        }

        if (frame.Lines.Count > 1)
        {
            frame.Lines.Sort(StringComparer.Ordinal);
        }

        var sb = new StringBuilder(128);
        if (frame.TypeName is not null)
        {
            sb.Append(frame.TypeName).Append(':');
        }

        sb.Append("[\n");
        for (var i = 0; i < frame.Lines.Count; i++)
        {
            if (i > 0)
            {
                sb.Append('\n');
            }

            sb.Append(frame.Lines[i]);
        }

        sb.Append('\n').Append(Indent(frame.Depth - 1)).Append(']');
        return sb.ToString();
    }

    private static string Indent(int depth)
    {
        if (depth <= 0)
        {
            return string.Empty;
        }

        return depth < IndentCache.Length ? IndentCache[depth] : new string(' ', depth * 4);
    }

    public static string NormalizeLineEndings(string input)
    {
        if (string.IsNullOrEmpty(input) || input.IndexOf('\r') < 0)
        {
            return input;
        }

        var replaced = input.Replace("\r\n", "\n", StringComparison.Ordinal);
        return replaced.IndexOf('\r') < 0 ? replaced : replaced.Replace('\r', '\n');
    }

    public static string NormalizeSql(string sql)
    {
        if (string.IsNullOrWhiteSpace(sql))
        {
            return string.Empty;
        }

        var normalized = NormalizeLineEndings(sql.Trim());
        var sb = new StringBuilder(normalized.Length);
        var prevWhitespace = false;
        foreach (var ch in normalized)
        {
            if (char.IsWhiteSpace(ch))
            {
                if (!prevWhitespace)
                {
                    sb.Append(' ');
                    prevWhitespace = true;
                }
            }
            else
            {
                sb.Append(ch);
                prevWhitespace = false;
            }
        }

        return sb.ToString();
    }
}
