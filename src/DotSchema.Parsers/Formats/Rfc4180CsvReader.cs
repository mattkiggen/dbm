using System.Runtime.CompilerServices;
using DotSchema.Core.Abstractions;

namespace DotSchema.Parsers.Formats;

public sealed class Rfc4180CsvReader : ICsvReader
{
    public CsvData Read(string content, char separator = ',', char quoteChar = '"', string? commentLineStartsWith = "#")
    {
        if (string.IsNullOrEmpty(content))
        {
            return new CsvData([], []);
        }

        var span = content.AsSpan();
        var pos = 0;
        if (span[0] == '\uFEFF')
        {
            pos = 1;
            if (pos >= span.Length)
            {
                return new CsvData([], []);
            }
        }

        var hasCommentPrefix = !string.IsNullOrEmpty(commentLineStartsWith);
        var commentPrefix = hasCommentPrefix ? commentLineStartsWith!.AsSpan() : default;
        var commentFirst = hasCommentPrefix ? commentPrefix[0] : '\0';
        char[]? escapedBuf = null;

        // Parse header record first
        var headers = ReadHeaderRecord(
            span,
            ref pos,
            separator,
            quoteChar,
            hasCommentPrefix,
            commentPrefix,
            commentFirst,
            ref escapedBuf);

        if (headers is null)
        {
            return new CsvData([], []);
        }

        var colCount = headers.Length;
        var estimatedRows = Math.Clamp((span.Length - pos) / 64, 16, 1_000_000);
        var rows = new List<IReadOnlyList<string?>>(estimatedRows);
        var len = span.Length;

        while (pos < len)
        {
            var c = span[pos];
            if (c == '\n')
            {
                pos++;
                continue;
            }

            if (c == '\r')
            {
                pos += (pos + 1 < len && span[pos + 1] == '\n') ? 2 : 1;
                continue;
            }

            if (hasCommentPrefix && (c == commentFirst || c == ' ' || c == '\t') && IsCommentLine(span, pos, commentPrefix))
            {
                SkipToNextLine(span, ref pos);
                continue;
            }

            var row = ReadDataRecord(span, ref pos, colCount, separator, quoteChar, ref escapedBuf);
            if (row is not null)
            {
                rows.Add(row);
            }
        }

        return new CsvData(headers, rows);
    }

    private static string[]? ReadHeaderRecord(
        ReadOnlySpan<char> span,
        ref int pos,
        char separator,
        char quoteChar,
        bool hasCommentPrefix,
        ReadOnlySpan<char> commentPrefix,
        char commentFirst,
        ref char[]? escapedBuf)
    {
        var len = span.Length;
        while (pos < len)
        {
            var c = span[pos];
            if (c == '\n')
            {
                pos++;
                continue;
            }

            if (c == '\r')
            {
                pos += (pos + 1 < len && span[pos + 1] == '\n') ? 2 : 1;
                continue;
            }

            if (hasCommentPrefix && (c == commentFirst || c == ' ' || c == '\t') && IsCommentLine(span, pos, commentPrefix))
            {
                SkipToNextLine(span, ref pos);
                continue;
            }

            var list = new List<string>(16);
            var lineHadContent = false;

            while (true)
            {
                var field = ReadField(span, ref pos, separator, quoteChar, ref escapedBuf, out var hadContent);
                if (hadContent)
                {
                    lineHadContent = true;
                }

                list.Add(field);

                if (pos < len && span[pos] == separator)
                {
                    lineHadContent = true;
                    pos++;
                    if (pos == len)
                    {
                        list.Add(string.Empty);
                        break;
                    }

                    continue;
                }

                ConsumeNewline(span, ref pos);
                break;
            }

            if (lineHadContent && !(list.Count == 1 && string.IsNullOrWhiteSpace(list[0])))
            {
                return list.ToArray();
            }
        }

        return null;
    }

    private static string?[]? ReadDataRecord(
        ReadOnlySpan<char> span,
        ref int pos,
        int colCount,
        char separator,
        char quoteChar,
        ref char[]? escapedBuf)
    {
        var len = span.Length;
        var row = new string?[colCount];
        var idx = 0;
        var lineHadContent = false;

        while (true)
        {
            var field = ReadField(span, ref pos, separator, quoteChar, ref escapedBuf, out var hadContent);
            if (hadContent)
            {
                lineHadContent = true;
            }

            if ((uint)idx < (uint)row.Length)
            {
                row[idx] = field;
            }
            else
            {
                var grown = new string?[row.Length == 0 ? 4 : row.Length * 2];
                Array.Copy(row, grown, row.Length);
                row = grown;
                row[idx] = field;
            }

            idx++;

            if (pos < len && span[pos] == separator)
            {
                lineHadContent = true;
                pos++;
                if (pos == len)
                {
                    if ((uint)idx < (uint)row.Length)
                    {
                        row[idx] = string.Empty;
                    }
                    else
                    {
                        var grown = new string?[idx + 1];
                        Array.Copy(row, grown, row.Length);
                        row = grown;
                        row[idx] = string.Empty;
                    }

                    idx++;
                    break;
                }

                continue;
            }

            ConsumeNewline(span, ref pos);
            break;
        }

        if (!lineHadContent || (idx == 1 && string.IsNullOrWhiteSpace(row[0])))
        {
            return null;
        }

        if (idx > colCount && idx < row.Length)
        {
            Array.Resize(ref row, idx);
        }

        return row;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static string ReadField(
        ReadOnlySpan<char> span,
        ref int pos,
        char separator,
        char quoteChar,
        ref char[]? escapedBuf,
        out bool hadContent)
    {
        var len = span.Length;
        if (pos < len && span[pos] == quoteChar)
        {
            hadContent = true;
            return ReadQuotedField(span, ref pos, separator, quoteChar, ref escapedBuf);
        }

        var start = pos;
        var p = pos;
        while (p < len)
        {
            var c = span[p];
            if (c == separator || c == '\r' || c == '\n')
            {
                break;
            }

            p++;
        }

        pos = p;
        var fieldLen = p - start;
        if (fieldLen == 0)
        {
            hadContent = false;
            return string.Empty;
        }

        hadContent = true;
        var slice = span.Slice(start, fieldLen);
        if (fieldLen == 4 && slice[0] == 't' && slice[1] == 'r' && slice[2] == 'u' && slice[3] == 'e')
        {
            return "true";
        }

        if (fieldLen == 5 && slice[0] == 'f' && slice[1] == 'a' && slice[2] == 'l' && slice[3] == 's' && slice[4] == 'e')
        {
            return "false";
        }

        return slice.ToString();
    }

    private static string ReadQuotedField(
        ReadOnlySpan<char> span,
        ref int pos,
        char separator,
        char quoteChar,
        ref char[]? escapedBuf)
    {
        var len = span.Length;
        pos++; // skip opening quote
        var start = pos;
        var p = pos;

        // Fast path: scan until closing quote or \r
        while (p < len)
        {
            var c = span[p];
            if (c == quoteChar)
            {
                var afterQuote = p + 1;
                if (afterQuote >= len || span[afterQuote] != quoteChar)
                {
                    var result = p == start ? string.Empty : span.Slice(start, p - start).ToString();
                    pos = afterQuote;
                    ConsumeTrailingAfterQuote(span, ref pos, separator);
                    return result;
                }

                break; // doubled quote -> slow path
            }

            if (c == '\r')
            {
                break; // CRLF/CR inside quote -> slow path
            }

            p++;
        }

        if (p >= len)
        {
            pos = len;
            return p == start ? string.Empty : span.Slice(start, p - start).ToString();
        }

        // Slow path using reusable char[] buffer with chunked copy
        var buf = escapedBuf ??= new char[128];
        var initialLen = p - start;
        if (initialLen > buf.Length)
        {
            buf = escapedBuf = new char[Math.Max(buf.Length * 2, initialLen + 64)];
        }

        span.Slice(start, initialLen).CopyTo(buf);
        var bufLen = initialLen;

        while (p < len)
        {
            var c = span[p];
            if (c == quoteChar)
            {
                p++;
                if (p < len && span[p] == quoteChar)
                {
                    if (bufLen == buf.Length)
                    {
                        buf = GrowBuffer(ref escapedBuf, bufLen + 1);
                    }

                    buf[bufLen++] = quoteChar;
                    p++;
                }
                else
                {
                    break;
                }
            }
            else if (c == '\r')
            {
                if (bufLen == buf.Length)
                {
                    buf = GrowBuffer(ref escapedBuf, bufLen + 1);
                }

                buf[bufLen++] = '\n';
                p += (p + 1 < len && span[p + 1] == '\n') ? 2 : 1;
            }
            else
            {
                var chunkStart = p;
                p++;
                while (p < len)
                {
                    var ch = span[p];
                    if (ch == quoteChar || ch == '\r')
                    {
                        break;
                    }

                    p++;
                }

                var chunkLen = p - chunkStart;
                if (bufLen + chunkLen > buf.Length)
                {
                    buf = GrowBuffer(ref escapedBuf, bufLen + chunkLen + 64);
                }

                span.Slice(chunkStart, chunkLen).CopyTo(buf.AsSpan(bufLen));
                bufLen += chunkLen;
            }
        }

        pos = p;
        ConsumeTrailingAfterQuote(span, ref pos, separator);
        return bufLen == 0 ? string.Empty : new string(buf, 0, bufLen);
    }

    private static char[] GrowBuffer(ref char[]? escapedBuf, int minCapacity)
    {
        var old = escapedBuf!;
        var newSize = Math.Max(old.Length * 2, minCapacity);
        var grown = new char[newSize];
        Array.Copy(old, grown, old.Length);
        escapedBuf = grown;
        return grown;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void ConsumeTrailingAfterQuote(ReadOnlySpan<char> span, ref int pos, char separator)
    {
        var len = span.Length;
        while (pos < len)
        {
            var c = span[pos];
            if (c == separator || c == '\n' || c == '\r')
            {
                return;
            }

            pos++;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void ConsumeNewline(ReadOnlySpan<char> span, ref int pos)
    {
        var len = span.Length;
        if (pos >= len)
        {
            return;
        }

        var c = span[pos];
        if (c == '\n')
        {
            pos++;
        }
        else if (c == '\r')
        {
            pos += (pos + 1 < len && span[pos + 1] == '\n') ? 2 : 1;
        }
    }

    private static void SkipToNextLine(ReadOnlySpan<char> span, ref int pos)
    {
        var len = span.Length;
        while (pos < len)
        {
            var c = span[pos];
            if (c == '\n')
            {
                pos++;
                return;
            }

            if (c == '\r')
            {
                pos += (pos + 1 < len && span[pos + 1] == '\n') ? 2 : 1;
                return;
            }

            pos++;
        }
    }

    private static bool IsCommentLine(ReadOnlySpan<char> span, int pos, ReadOnlySpan<char> commentPrefix)
    {
        var len = span.Length;
        while (pos < len && (span[pos] == ' ' || span[pos] == '\t'))
        {
            pos++;
        }

        return span[pos..].StartsWith(commentPrefix, StringComparison.Ordinal);
    }
}
