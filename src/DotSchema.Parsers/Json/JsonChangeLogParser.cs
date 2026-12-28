using System.Text.Json;
using DotSchema.Core.Abstractions;
using DotSchema.Core.Exceptions;
using DotSchema.Core.Expressions;
using DotSchema.Core.Model;
using DotSchema.Parsers.Common;

namespace DotSchema.Parsers.Json;

public sealed class JsonChangeLogParser : IChangeLogParser
{
    private static readonly string[] Extensions = [".json"];

    public IReadOnlyList<string> SupportedExtensions => Extensions;

    public bool CanParse(string filePath)
    {
        var ext = Path.GetExtension(filePath);
        return string.Equals(ext, ".json", StringComparison.OrdinalIgnoreCase);
    }

    public DatabaseChangeLog Parse(string filePath, string content, PropertySubstitutor? properties = null)
    {
        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(content, new JsonDocumentOptions
            {
                AllowTrailingCommas = true,
                CommentHandling = JsonCommentHandling.Skip
            });
        }
        catch (JsonException ex)
        {
            var line = ex.LineNumber.HasValue ? (int)(ex.LineNumber.Value + 1) : (int?)null;
            throw new ChangeLogParseException($"Invalid JSON: {ex.Message}", filePath, line, ex);
        }

        using (doc)
        {
            var root = ConvertElement(doc.RootElement);
            return ChangeModelMapper.ParseChangeLog(root, filePath, properties);
        }
    }

    private static StructuredNode ConvertElement(JsonElement el) => el.ValueKind switch
    {
        JsonValueKind.Null or JsonValueKind.Undefined => StructuredNode.NullNode,
        JsonValueKind.True => StructuredNode.Boolean(true),
        JsonValueKind.False => StructuredNode.Boolean(false),
        JsonValueKind.Number => StructuredNode.Number(el.GetRawText()),
        JsonValueKind.String => StructuredNode.Scalar(el.GetString() ?? string.Empty),
        JsonValueKind.Array => StructuredNode.Array(el.EnumerateArray().Select(ConvertElement).ToList()),
        JsonValueKind.Object => StructuredNode.Object(
            el.EnumerateObject()
                .Select(static p => new KeyValuePair<string, StructuredNode>(p.Name, ConvertElement(p.Value)))
                .ToList()),
        _ => StructuredNode.NullNode
    };
}
