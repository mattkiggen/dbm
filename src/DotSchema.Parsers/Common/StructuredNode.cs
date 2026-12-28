using System.Globalization;
using System.Runtime.CompilerServices;
using DotSchema.Core.Exceptions;
using DotSchema.Core.Expressions;

namespace DotSchema.Parsers.Common;

internal enum StructuredNodeKind
{
    Null,
    Scalar,
    Bool,
    Number,
    Array,
    Object
}

internal sealed class StructuredNode
{
    public static readonly StructuredNode NullNode = new(StructuredNodeKind.Null);
    public static readonly StructuredNode TrueNode = new(StructuredNodeKind.Bool, text: "true", boolValue: true);
    public static readonly StructuredNode FalseNode = new(StructuredNodeKind.Bool, text: "false", boolValue: false);

    public StructuredNodeKind Kind { get; }
    public string? Text { get; }
    public bool BoolValue { get; }
    public IReadOnlyList<StructuredNode>? Items { get; }
    public IReadOnlyList<KeyValuePair<string, StructuredNode>>? Properties { get; }
    public int LineNumber { get; }

    private StructuredNode(
        StructuredNodeKind kind,
        string? text = null,
        bool boolValue = false,
        IReadOnlyList<StructuredNode>? items = null,
        IReadOnlyList<KeyValuePair<string, StructuredNode>>? properties = null,
        int lineNumber = 0)
    {
        Kind = kind;
        Text = text;
        BoolValue = boolValue;
        Items = items;
        Properties = properties;
        LineNumber = lineNumber;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static StructuredNode Scalar(string value, int lineNumber = 0) =>
        new(StructuredNodeKind.Scalar, text: value, lineNumber: lineNumber);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static StructuredNode Boolean(bool value, int lineNumber = 0) =>
        lineNumber == 0
            ? (value ? TrueNode : FalseNode)
            : new(StructuredNodeKind.Bool, text: value ? "true" : "false", boolValue: value, lineNumber: lineNumber);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static StructuredNode Number(string rawNumber, int lineNumber = 0) =>
        new(StructuredNodeKind.Number, text: rawNumber, lineNumber: lineNumber);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static StructuredNode Array(IReadOnlyList<StructuredNode> items, int lineNumber = 0) =>
        new(StructuredNodeKind.Array, items: items, lineNumber: lineNumber);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static StructuredNode Object(IReadOnlyList<KeyValuePair<string, StructuredNode>> properties, int lineNumber = 0) =>
        new(StructuredNodeKind.Object, properties: properties, lineNumber: lineNumber);

    public bool TryGetProperty(string name, out StructuredNode? value)
    {
        var props = Properties;
        if (props is not null)
        {
            if (props is List<KeyValuePair<string, StructuredNode>> list)
            {
                for (var i = 0; i < list.Count; i++)
                {
                    var kvp = list[i];
                    if (string.Equals(kvp.Key, name, StringComparison.OrdinalIgnoreCase))
                    {
                        value = kvp.Value;
                        return true;
                    }
                }
            }
            else if (props is KeyValuePair<string, StructuredNode>[] arr)
            {
                for (var i = 0; i < arr.Length; i++)
                {
                    var kvp = arr[i];
                    if (string.Equals(kvp.Key, name, StringComparison.OrdinalIgnoreCase))
                    {
                        value = kvp.Value;
                        return true;
                    }
                }
            }
            else
            {
                var count = props.Count;
                for (var i = 0; i < count; i++)
                {
                    var kvp = props[i];
                    if (string.Equals(kvp.Key, name, StringComparison.OrdinalIgnoreCase))
                    {
                        value = kvp.Value;
                        return true;
                    }
                }
            }
        }

        value = null;
        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public StructuredNode? GetProperty(string name) =>
        TryGetProperty(name, out var value) ? value : null;

    public string? AsString(PropertySubstitutor? props = null)
    {
        if (Kind == StructuredNodeKind.Null)
        {
            return null;
        }

        var raw = Kind switch
        {
            StructuredNodeKind.Bool => BoolValue ? "true" : "false",
            StructuredNodeKind.Scalar or StructuredNodeKind.Number => Text,
            _ => null
        };

        return props is not null ? props.Substitute(raw) : raw;
    }

    public bool? GetBool(string name, PropertySubstitutor? props = null)
    {
        var node = GetProperty(name);
        return node is null ? null : ParseBool(node, props);
    }

    public bool GetBool(string name, bool defaultValue, PropertySubstitutor? props = null) =>
        GetBool(name, props) ?? defaultValue;

    public long? GetInt64(string name, PropertySubstitutor? props = null)
    {
        var node = GetProperty(name);
        if (node is null || node.Kind == StructuredNodeKind.Null)
        {
            return null;
        }

        var text = node.AsString(props);
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        if (long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var result))
        {
            return result;
        }

        throw new ChangeLogParseException($"Invalid integer value '{text}' for property '{name}'.", lineNumber: node.LineNumber);
    }

    public int? GetInt32(string name, PropertySubstitutor? props = null)
    {
        var value = GetInt64(name, props);
        return value.HasValue ? checked((int)value.Value) : null;
    }

    public string? GetString(string name, PropertySubstitutor? props = null) =>
        GetProperty(name)?.AsString(props);

    public string GetRequiredString(string name, string context, string? filePath, PropertySubstitutor? props = null)
    {
        var value = GetString(name, props);
        if (string.IsNullOrEmpty(value))
        {
            throw new ChangeLogParseException($"Missing required property '{name}' in '{context}'.", filePath, LineNumber > 0 ? LineNumber : null);
        }

        return value;
    }

    public static bool? ParseBool(StructuredNode node, PropertySubstitutor? props = null)
    {
        if (node.Kind == StructuredNodeKind.Null)
        {
            return null;
        }

        if (node.Kind == StructuredNodeKind.Bool)
        {
            return node.BoolValue;
        }

        var text = node.AsString(props);
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var parsed = ParseBoolSpan(text.AsSpan());
        if (parsed.HasValue)
        {
            return parsed.Value;
        }

        throw new ChangeLogParseException($"Invalid boolean value '{text.Trim()}'.", lineNumber: node.LineNumber);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool? ParseBoolString(string? text) =>
        string.IsNullOrWhiteSpace(text) ? null : ParseBoolSpan(text.AsSpan());

    public static bool? ParseBoolSpan(ReadOnlySpan<char> text)
    {
        var trimmed = text.Trim();
        if (trimmed.IsEmpty)
        {
            return null;
        }

        if (trimmed.Length == 1)
        {
            return trimmed[0] switch
            {
                '1' or 'y' or 'Y' => true,
                '0' or 'n' or 'N' => false,
                _ => null
            };
        }

        if (trimmed.Equals("true", StringComparison.OrdinalIgnoreCase) ||
            trimmed.Equals("yes", StringComparison.OrdinalIgnoreCase) ||
            trimmed.Equals("on", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (trimmed.Equals("false", StringComparison.OrdinalIgnoreCase) ||
            trimmed.Equals("no", StringComparison.OrdinalIgnoreCase) ||
            trimmed.Equals("off", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return null;
    }
}

internal sealed class ObjectBuilder
{
    private readonly List<KeyValuePair<string, StructuredNode>> _props = [];

    public void Add(string key, string? value)
    {
        if (value is not null)
        {
            _props.Add(new KeyValuePair<string, StructuredNode>(key, StructuredNode.Scalar(value)));
        }
    }

    public void Add(string key, bool? value)
    {
        if (value.HasValue)
        {
            _props.Add(new KeyValuePair<string, StructuredNode>(key, StructuredNode.Boolean(value.Value)));
        }
    }

    public void Add(string key, bool value, bool defaultValue)
    {
        if (value != defaultValue)
        {
            _props.Add(new KeyValuePair<string, StructuredNode>(key, StructuredNode.Boolean(value)));
        }
    }

    public void Add(string key, long? value)
    {
        if (value.HasValue)
        {
            _props.Add(new KeyValuePair<string, StructuredNode>(key, StructuredNode.Number(value.Value.ToString(CultureInfo.InvariantCulture))));
        }
    }

    public void Add(string key, int? value)
    {
        if (value.HasValue)
        {
            _props.Add(new KeyValuePair<string, StructuredNode>(key, StructuredNode.Number(value.Value.ToString(CultureInfo.InvariantCulture))));
        }
    }

    public void Add(string key, StructuredNode? node)
    {
        if (node is not null)
        {
            _props.Add(new KeyValuePair<string, StructuredNode>(key, node));
        }
    }

    public StructuredNode Build() => StructuredNode.Object(_props);
}
