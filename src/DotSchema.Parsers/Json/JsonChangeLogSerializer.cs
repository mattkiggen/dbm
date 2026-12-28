using System.Globalization;
using System.Text;
using System.Text.Json;
using DotSchema.Core.Abstractions;
using DotSchema.Core.Model;
using DotSchema.Parsers.Common;

namespace DotSchema.Parsers.Json;

public sealed class JsonChangeLogSerializer : IChangeLogSerializer
{
    private static readonly string[] Extensions = [".json"];

    public string Format => "json";
    public IReadOnlyList<string> SupportedExtensions => Extensions;

    public string Serialize(DatabaseChangeLog changeLog, IDatabaseDialect? dialect = null)
    {
        ArgumentNullException.ThrowIfNull(changeLog);

        var root = ChangeModelExporter.ExportChangeLog(changeLog);
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true }))
        {
            WriteNode(writer, root);
        }

        return Encoding.UTF8.GetString(stream.ToArray());
    }

    private static void WriteNode(Utf8JsonWriter writer, StructuredNode node)
    {
        switch (node.Kind)
        {
            case StructuredNodeKind.Null:
                writer.WriteNullValue();
                break;
            case StructuredNodeKind.Bool:
                writer.WriteBooleanValue(node.BoolValue);
                break;
            case StructuredNodeKind.Number:
                if (long.TryParse(node.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var i64))
                {
                    writer.WriteNumberValue(i64);
                }
                else if (decimal.TryParse(node.Text, NumberStyles.Number, CultureInfo.InvariantCulture, out var dec))
                {
                    writer.WriteNumberValue(dec);
                }
                else
                {
                    writer.WriteStringValue(node.Text ?? string.Empty);
                }

                break;
            case StructuredNodeKind.Scalar:
                writer.WriteStringValue(node.Text ?? string.Empty);
                break;
            case StructuredNodeKind.Array:
                writer.WriteStartArray();
                if (node.Items is not null)
                {
                    foreach (var item in node.Items)
                    {
                        WriteNode(writer, item);
                    }
                }

                writer.WriteEndArray();
                break;
            case StructuredNodeKind.Object:
                writer.WriteStartObject();
                if (node.Properties is not null)
                {
                    foreach (var kvp in node.Properties)
                    {
                        writer.WritePropertyName(kvp.Key);
                        WriteNode(writer, kvp.Value);
                    }
                }

                writer.WriteEndObject();
                break;
        }
    }
}
