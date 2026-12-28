using System.Globalization;
using System.Text;
using DotSchema.Core.Abstractions;

namespace DotSchema.Parsers.Formats;

public sealed class PropertiesFileParser : IPropertiesFileParser
{
    public IReadOnlyDictionary<string, string> Parse(string content)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrEmpty(content))
        {
            return result;
        }

        var normalized = content.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        if (normalized.Length > 0 && normalized[0] == '\uFEFF')
        {
            normalized = normalized[1..];
        }

        var lines = normalized.Split('\n');
        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i];
            var trimmedStart = line.TrimStart();
            if (trimmedStart.Length == 0 || trimmedStart[0] is '#' or '!')
            {
                continue;
            }

            // Handle backslash line continuation
            var logicalLine = new StringBuilder(trimmedStart);
            while (EndsWithUnescapedBackslash(logicalLine))
            {
                logicalLine.Length--; // drop trailing '\'
                i++;
                if (i >= lines.Length)
                {
                    break;
                }

                logicalLine.Append(lines[i].TrimStart());
            }

            var full = logicalLine.ToString();
            var sepIdx = FindSeparatorIndex(full);
            string rawKey;
            string rawValue;

            if (sepIdx < 0)
            {
                rawKey = full.Trim();
                rawValue = string.Empty;
            }
            else
            {
                rawKey = full[..sepIdx].Trim();
                var afterSep = sepIdx + 1;
                while (afterSep < full.Length && char.IsWhiteSpace(full[afterSep]))
                {
                    afterSep++;
                }

                // In Java .properties format, ':' or '=' can follow whitespace separator
                if ((full[sepIdx] == ' ' || full[sepIdx] == '\t') && afterSep < full.Length && (full[afterSep] is '=' or ':'))
                {
                    afterSep++;
                    while (afterSep < full.Length && char.IsWhiteSpace(full[afterSep]))
                    {
                        afterSep++;
                    }
                }

                rawValue = afterSep < full.Length ? full[afterSep..] : string.Empty;
            }

            var key = Unescape(rawKey);
            var value = Unescape(rawValue);
            if (key.Length > 0)
            {
                result[key] = value;
            }
        }

        return result;
    }

    private static bool EndsWithUnescapedBackslash(StringBuilder sb)
    {
        var count = 0;
        for (var i = sb.Length - 1; i >= 0 && sb[i] == '\\'; i--)
        {
            count++;
        }

        return (count & 1) == 1;
    }

    private static int FindSeparatorIndex(string line)
    {
        var escaped = false;
        for (var i = 0; i < line.Length; i++)
        {
            var c = line[i];
            if (escaped)
            {
                escaped = false;
                continue;
            }

            if (c == '\\')
            {
                escaped = true;
                continue;
            }

            if (c is '=' or ':' or ' ' or '\t')
            {
                return i;
            }
        }

        return -1;
    }

    private static string Unescape(string input)
    {
        if (!input.Contains('\\', StringComparison.Ordinal))
        {
            return input;
        }

        var sb = new StringBuilder(input.Length);
        for (var i = 0; i < input.Length; i++)
        {
            var c = input[i];
            if (c == '\\' && i + 1 < input.Length)
            {
                var next = input[++i];
                switch (next)
                {
                    case 'n': sb.Append('\n'); break;
                    case 'r': sb.Append('\r'); break;
                    case 't': sb.Append('\t'); break;
                    case 'f': sb.Append('\f'); break;
                    case '\\': sb.Append('\\'); break;
                    case ':': sb.Append(':'); break;
                    case '=': sb.Append('='); break;
                    case ' ': sb.Append(' '); break;
                    case 'u' when i + 4 < input.Length:
                        if (ushort.TryParse(input.AsSpan(i + 1, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var code))
                        {
                            sb.Append((char)code);
                            i += 4;
                        }
                        else
                        {
                            sb.Append("\\u");
                        }

                        break;
                    default:
                        sb.Append(next);
                        break;
                }
            }
            else
            {
                sb.Append(c);
            }
        }

        return sb.ToString();
    }
}
