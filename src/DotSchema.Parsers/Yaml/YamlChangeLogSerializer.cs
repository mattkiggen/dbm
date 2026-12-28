using System.Globalization;
using System.Text;
using DotSchema.Core.Abstractions;
using DotSchema.Core.Model;
using DotSchema.Parsers.Common;

namespace DotSchema.Parsers.Yaml;

public sealed class YamlChangeLogSerializer : IChangeLogSerializer
{
    private static readonly string[] Extensions = [".yaml", ".yml"];

    public string Format => "yaml";
    public IReadOnlyList<string> SupportedExtensions => Extensions;

    public string Serialize(DatabaseChangeLog changeLog, IDatabaseDialect? dialect = null)
    {
        ArgumentNullException.ThrowIfNull(changeLog);

        var root = ChangeModelExporter.ExportChangeLog(changeLog);
        var sb = new StringBuilder();
        WriteNode(sb, root, indent: 0, isArrayItem: false);
        return sb.ToString();
    }

    private static void WriteNode(StringBuilder sb, StructuredNode node, int indent, bool isArrayItem)
    {
        switch (node.Kind)
        {
            case StructuredNodeKind.Null:
                sb.AppendLine("null");
                break;
            case StructuredNodeKind.Bool:
                sb.AppendLine(node.BoolValue ? "true" : "false");
                break;
            case StructuredNodeKind.Number:
                sb.AppendLine(node.Text ?? "0");
                break;
            case StructuredNodeKind.Scalar:
                WriteScalar(sb, node.Text ?? string.Empty, indent);
                break;
            case StructuredNodeKind.Array:
                if (node.Items is null || node.Items.Count == 0)
                {
                    sb.AppendLine("[]");
                    break;
                }

                if (!isArrayItem && sb.Length > 0 && sb[^1] != '\n')
                {
                    sb.AppendLine();
                }

                foreach (var item in node.Items)
                {
                    AppendIndent(sb, indent);
                    sb.Append("- ");
                    if (item.Kind is StructuredNodeKind.Object && item.Properties is { Count: > 0 })
                    {
                        WriteObjectInlineFirst(sb, item, indent + 2);
                    }
                    else if (item.Kind is StructuredNodeKind.Array && item.Items is { Count: > 0 })
                    {
                        sb.AppendLine();
                        WriteNode(sb, item, indent + 2, isArrayItem: true);
                    }
                    else
                    {
                        WriteNode(sb, item, indent + 2, isArrayItem: true);
                    }
                }

                break;
            case StructuredNodeKind.Object:
                if (node.Properties is null || node.Properties.Count == 0)
                {
                    sb.AppendLine("{}");
                    break;
                }

                if (!isArrayItem && sb.Length > 0 && sb[^1] != '\n')
                {
                    sb.AppendLine();
                }

                WriteObjectProperties(sb, node.Properties, indent, skipFirstIndent: false);
                break;
        }
    }

    private static void WriteObjectInlineFirst(StringBuilder sb, StructuredNode obj, int indent)
    {
        WriteObjectProperties(sb, obj.Properties!, indent, skipFirstIndent: true);
    }

    private static void WriteObjectProperties(
        StringBuilder sb,
        IReadOnlyList<KeyValuePair<string, StructuredNode>> props,
        int indent,
        bool skipFirstIndent)
    {
        for (var i = 0; i < props.Count; i++)
        {
            var kvp = props[i];
            if (!(i == 0 && skipFirstIndent))
            {
                AppendIndent(sb, indent);
            }

            sb.Append(FormatKey(kvp.Key));
            sb.Append(':');

            var val = kvp.Value;
            if ((val.Kind == StructuredNodeKind.Object && val.Properties is { Count: > 0 }) ||
                (val.Kind == StructuredNodeKind.Array && val.Items is { Count: > 0 }))
            {
                sb.AppendLine();
                WriteNode(sb, val, indent + 2, isArrayItem: true);
            }
            else
            {
                sb.Append(' ');
                WriteNode(sb, val, indent + 2, isArrayItem: true);
            }
        }
    }

    private static void WriteScalar(StringBuilder sb, string text, int indent)
    {
        if (text.Contains('\n', StringComparison.Ordinal))
        {
            var normalized = text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
            var hasTrailingNewline = normalized.EndsWith('\n');
            var body = hasTrailingNewline ? normalized[..^1] : normalized;
            sb.AppendLine(hasTrailingNewline ? "|" : "|-");
            foreach (var line in body.Split('\n'))
            {
                if (line.Length > 0)
                {
                    AppendIndent(sb, indent);
                    sb.AppendLine(line);
                }
                else
                {
                    sb.AppendLine();
                }
            }

            return;
        }

        if (NeedsQuoting(text))
        {
            sb.Append('"');
            foreach (var c in text)
            {
                switch (c)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    case '\0': sb.Append("\\0"); break;
                    default: sb.Append(c); break;
                }
            }

            sb.AppendLine("\"");
            return;
        }

        sb.AppendLine(text);
    }

    private static string FormatKey(string key) => NeedsQuoting(key) ? $"\"{key.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal)}\"" : key;

    private static bool NeedsQuoting(string text)
    {
        if (text.Length == 0)
        {
            return true;
        }

        if (char.IsWhiteSpace(text[0]) || char.IsWhiteSpace(text[^1]))
        {
            return true;
        }

        if (text is "true" or "false" or "null" or "True" or "False" or "Null" or "TRUE" or "FALSE" or "NULL" or "~" or "yes" or "no" or "on" or "off" or "y" or "n")
        {
            return true;
        }

        if (long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out _) ||
            double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out _))
        {
            return true;
        }

        if (text[0] is '-' or '?' or ':' or '[' or ']' or '{' or '}' or '#' or '&' or '*' or '!' or '|' or '>' or '\'' or '"' or '%' or '@' or '`')
        {
            return true;
        }

        if (text.Contains(": ", StringComparison.Ordinal) ||
            text.Contains(" #", StringComparison.Ordinal) ||
            text.EndsWith(':') ||
            text.Contains('{') ||
            text.Contains('}') ||
            text.Contains('[') ||
            text.Contains(']') ||
            text.Contains(','))
        {
            return true;
        }

        return false;
    }

    private static void AppendIndent(StringBuilder sb, int count)
    {
        sb.Append(' ', count);
    }
}
