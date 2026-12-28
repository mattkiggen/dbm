using System.Buffers;
using System.Buffers.Text;
using System.Text;

namespace DotSchema.Core.Checksum;

/// <summary>
/// Deterministic, zero-reflection canonical writer used to produce stable checksums
/// across all Liquibase change types in Native AOT builds.
/// </summary>
public sealed class CanonicalWriter
{
    private const int DefaultBufferSize = 1024;
    private const int MaxRetainedBufferSize = 64 * 1024;
    private const int MaxRetainedPoolArray = 1024;

    private static readonly SearchValues<char> SpecialChars = SearchValues.Create("\\\"\r\n\t");

    [ThreadStatic]
    private static CanonicalWriter? t_cached;

    private byte[] _buffer = new byte[DefaultBufferSize];
    private int _pos;

    internal static CanonicalWriter Rent()
    {
        var writer = t_cached;
        if (writer is not null)
        {
            t_cached = null;
            writer._pos = 0;
            return writer;
        }

        return new CanonicalWriter();
    }

    internal static void Return(CanonicalWriter writer)
    {
        if (writer._buffer.Length <= MaxRetainedBufferSize)
        {
            writer._pos = 0;
            t_cached = writer;
        }
    }

    internal ReadOnlySpan<byte> WrittenSpan => _buffer.AsSpan(0, _pos);

    internal void Reset() => _pos = 0;

    public void BeginObject(string typeName)
    {
        WriteUtf8(typeName.AsSpan());
        WriteByte((byte)'{');
    }

    public void EndObject()
    {
        WriteByte((byte)'}');
    }

    public void Field(string name, string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return;
        }

        WriteUtf8(name.AsSpan());
        WriteByte((byte)'=');
        WriteNormalizedString(value.AsSpan());
        WriteByte((byte)';');
    }

    public void FieldNormalizedSql(string name, string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return;
        }

        WriteUtf8(name.AsSpan());
        WriteByte((byte)'=');
        WriteNormalizedString(value.AsSpan().Trim());
        WriteByte((byte)';');
    }

    public void Field(string name, bool? value)
    {
        if (!value.HasValue)
        {
            return;
        }

        WriteUtf8(name.AsSpan());
        WriteByte((byte)'=');
        WriteAsciiLiteral(value.Value ? "true"u8 : "false"u8);
        WriteByte((byte)';');
    }

    public void Field(string name, bool value, bool defaultValue = false)
    {
        if (value == defaultValue)
        {
            return;
        }

        WriteUtf8(name.AsSpan());
        WriteByte((byte)'=');
        WriteAsciiLiteral(value ? "true"u8 : "false"u8);
        WriteByte((byte)';');
    }

    public void Field(string name, int? value)
    {
        if (!value.HasValue)
        {
            return;
        }

        WriteUtf8(name.AsSpan());
        WriteByte((byte)'=');
        EnsureCapacity(12);
        Utf8Formatter.TryFormat(value.Value, _buffer.AsSpan(_pos), out var written);
        _pos += written;
        WriteByte((byte)';');
    }

    public void Field(string name, long? value)
    {
        if (!value.HasValue)
        {
            return;
        }

        WriteUtf8(name.AsSpan());
        WriteByte((byte)'=');
        EnsureCapacity(21);
        Utf8Formatter.TryFormat(value.Value, _buffer.AsSpan(_pos), out var written);
        _pos += written;
        WriteByte((byte)';');
    }

    public void Field<T>(string name, IReadOnlyList<T>? items, Action<CanonicalWriter, T> writeItem)
    {
        if (items is null || items.Count == 0)
        {
            return;
        }

        WriteUtf8(name.AsSpan());
        WriteAsciiLiteral("=["u8);
        for (var i = 0; i < items.Count; i++)
        {
            if (i > 0)
            {
                WriteByte((byte)',');
            }

            writeItem(this, items[i]);
        }

        WriteAsciiLiteral("];"u8);
    }

    public void Field(string name, IReadOnlyList<string>? items)
    {
        if (items is null || items.Count == 0)
        {
            return;
        }

        WriteUtf8(name.AsSpan());
        WriteAsciiLiteral("=["u8);
        for (var i = 0; i < items.Count; i++)
        {
            if (i > 0)
            {
                WriteByte((byte)',');
            }

            WriteNormalizedString(items[i].AsSpan());
        }

        WriteAsciiLiteral("];"u8);
    }

    public void Field(string name, IReadOnlyDictionary<string, string>? map)
    {
        if (map is null || map.Count == 0)
        {
            return;
        }

        WriteUtf8(name.AsSpan());
        WriteAsciiLiteral("={"u8);

        if (map.Count == 1)
        {
            foreach (var kvp in map)
            {
                WriteNormalizedString(kvp.Key.AsSpan());
                WriteByte((byte)':');
                WriteNormalizedString(kvp.Value.AsSpan());
            }

            WriteAsciiLiteral("};"u8);
            return;
        }

        var count = map.Count;
        var rented = count <= MaxRetainedPoolArray ? ArrayPool<string>.Shared.Rent(count) : new string[count];
        try
        {
            var idx = 0;
            foreach (var key in map.Keys)
            {
                rented[idx++] = key;
            }

            Array.Sort(rented, 0, count, StringComparer.Ordinal);

            for (var i = 0; i < count; i++)
            {
                if (i > 0)
                {
                    WriteByte((byte)',');
                }

                var key = rented[i];
                WriteNormalizedString(key.AsSpan());
                WriteByte((byte)':');
                WriteNormalizedString(map[key].AsSpan());
            }
        }
        finally
        {
            if (count <= MaxRetainedPoolArray)
            {
                ArrayPool<string>.Shared.Return(rented, clearArray: true);
            }
        }

        WriteAsciiLiteral("};"u8);
    }

    public void WriteRaw(string text)
    {
        WriteUtf8(text.AsSpan());
    }

    internal void WriteNormalizedSqlRaw(ReadOnlySpan<char> sql)
    {
        var trimmed = sql.Trim();
        while (!trimmed.IsEmpty)
        {
            var idx = trimmed.IndexOf('\r');
            if (idx < 0)
            {
                WriteUtf8(trimmed);
                return;
            }

            if (idx > 0)
            {
                WriteUtf8(trimmed[..idx]);
            }

            WriteByte((byte)'\n');
            if (idx + 1 < trimmed.Length && trimmed[idx + 1] == '\n')
            {
                idx++;
            }

            trimmed = trimmed[(idx + 1)..];
        }
    }

    public static string NormalizeLineEndings(string input)
    {
        if (input.IndexOf('\r') < 0)
        {
            return input;
        }

        var replaced = input.Replace("\r\n", "\n", StringComparison.Ordinal);
        return replaced.IndexOf('\r') < 0 ? replaced : replaced.Replace('\r', '\n');
    }

    public static string NormalizeSql(string sql)
    {
        return NormalizeLineEndings(sql).Trim();
    }

    private void WriteNormalizedString(ReadOnlySpan<char> value)
    {
        WriteByte((byte)'"');

        while (!value.IsEmpty)
        {
            var idx = value.IndexOfAny(SpecialChars);
            if (idx < 0)
            {
                WriteUtf8(value);
                break;
            }

            if (idx > 0)
            {
                WriteUtf8(value[..idx]);
            }

            var ch = value[idx];
            switch (ch)
            {
                case '\\':
                    WriteAsciiLiteral("\\\\"u8);
                    break;
                case '"':
                    WriteAsciiLiteral("\\\""u8);
                    break;
                case '\n':
                    WriteAsciiLiteral("\\n"u8);
                    break;
                case '\t':
                    WriteAsciiLiteral("\\t"u8);
                    break;
                case '\r':
                    WriteAsciiLiteral("\\n"u8);
                    if (idx + 1 < value.Length && value[idx + 1] == '\n')
                    {
                        idx++;
                    }
                    break;
            }

            value = value[(idx + 1)..];
        }

        WriteByte((byte)'"');
    }

    private void WriteUtf8(ReadOnlySpan<char> chars)
    {
        if (chars.IsEmpty)
        {
            return;
        }

        EnsureCapacity(chars.Length);
        var status = Ascii.FromUtf16(chars, _buffer.AsSpan(_pos), out var written);
        _pos += written;
        if (status == OperationStatus.Done)
        {
            return;
        }

        var remaining = chars[written..];
        var maxBytes = Encoding.UTF8.GetMaxByteCount(remaining.Length);
        EnsureCapacity(maxBytes);
        _pos += Encoding.UTF8.GetBytes(remaining, _buffer.AsSpan(_pos));
    }

    private void WriteByte(byte b)
    {
        if (_pos >= _buffer.Length)
        {
            Grow(1);
        }

        _buffer[_pos++] = b;
    }

    private void WriteAsciiLiteral(ReadOnlySpan<byte> literal)
    {
        EnsureCapacity(literal.Length);
        literal.CopyTo(_buffer.AsSpan(_pos));
        _pos += literal.Length;
    }

    private void EnsureCapacity(int additional)
    {
        if (_pos + additional > _buffer.Length)
        {
            Grow(additional);
        }
    }

    private void Grow(int additional)
    {
        var required = _pos + additional;
        var newSize = _buffer.Length * 2;
        if (newSize < required)
        {
            newSize = required;
        }

        Array.Resize(ref _buffer, newSize);
    }

    public override string ToString() => Encoding.UTF8.GetString(_buffer, 0, _pos);
}
