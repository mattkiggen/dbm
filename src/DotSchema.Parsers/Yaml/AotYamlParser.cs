using System.Globalization;
using System.Text;
using DotSchema.Core.Exceptions;
using DotSchema.Parsers.Common;

namespace DotSchema.Parsers.Yaml;

/// <summary>
/// Custom zero-reflection, Native AOT compatible YAML 1.2 subset parser.
/// Supports block/flow mappings and sequences, multiline | and > scalars with chomping,
/// anchors (&amp;), aliases (*), merge keys (&lt;&lt;), comments, single/double-quoted and plain scalars.
/// </summary>
internal sealed class AotYamlParser
{
    private readonly string[] _lines;
    private readonly string? _filePath;
    private readonly Dictionary<string, StructuredNode> _anchors = new(StringComparer.Ordinal);
    private int _lineIndex;

    private AotYamlParser(string content, string? filePath)
    {
        _filePath = filePath;
        var normalized = content.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        // Strip UTF-8 BOM if present
        if (normalized.Length > 0 && normalized[0] == '\uFEFF')
        {
            normalized = normalized[1..];
        }

        _lines = normalized.Split('\n');
        _lineIndex = 0;
    }

    public static StructuredNode Parse(string content, string? filePath = null)
    {
        var parser = new AotYamlParser(content ?? string.Empty, filePath);
        return parser.ParseDocument();
    }

    private StructuredNode ParseDocument()
    {
        SkipEmptyCommentsAndDirectives();
        if (_lineIndex < _lines.Length && IsDocMarker(_lines[_lineIndex], "---"))
        {
            _lineIndex++;
            SkipEmptyCommentsAndDirectives();
        }

        if (_lineIndex >= _lines.Length || IsDocMarker(_lines[_lineIndex], "..."))
        {
            return StructuredNode.NullNode;
        }

        var indent = CountIndent(_lines[_lineIndex]);
        var result = ParseNodeAtIndent(indent);

        SkipEmptyCommentsAndDirectives();
        if (_lineIndex < _lines.Length && IsDocMarker(_lines[_lineIndex], "..."))
        {
            _lineIndex++;
        }

        return result;
    }

    private StructuredNode ParseNodeAtIndent(int indent)
    {
        SkipEmptyAndComments();
        if (_lineIndex >= _lines.Length || IsDocMarker(_lines[_lineIndex], "..."))
        {
            return StructuredNode.NullNode;
        }

        var line = _lines[_lineIndex];
        var currentIndent = CountIndent(line);
        if (currentIndent < indent)
        {
            return StructuredNode.NullNode;
        }

        var content = line[currentIndent..];

        // Handle top-level anchor/alias on standalone line
        if (TryExtractLeadingAnchor(content, out var anchorName, out var afterAnchor))
        {
            var trimmedAfter = StripInlineComment(afterAnchor).Trim();
            if (trimmedAfter.Length == 0)
            {
                _lineIndex++;
                SkipEmptyAndComments();
                var anchored = _lineIndex < _lines.Length && CountIndent(_lines[_lineIndex]) >= currentIndent
                    ? ParseNodeAtIndent(CountIndent(_lines[_lineIndex]))
                    : StructuredNode.NullNode;
                _anchors[anchorName] = anchored;
                return anchored;
            }

            if (IsBlockScalarHeader(trimmedAfter, out var folded, out var chomp, out var explicitIndent))
            {
                var lineNo = _lineIndex + 1;
                _lineIndex++;
                var block = StructuredNode.Scalar(ParseBlockScalar(currentIndent, folded, chomp, explicitIndent), lineNo);
                _anchors[anchorName] = block;
                return block;
            }

            if (trimmedAfter.StartsWith('[') || trimmedAfter.StartsWith('{'))
            {
                var flowNode = ParseFlowValue(trimmedAfter, _lineIndex + 1);
                _anchors[anchorName] = flowNode;
                return flowNode;
            }

            var scalarNode = ParseScalar(trimmedAfter, _lineIndex + 1);
            _anchors[anchorName] = scalarNode;
            _lineIndex++;
            return scalarNode;
        }

        if (IsSequenceItem(content))
        {
            return ParseBlockSequence(currentIndent);
        }

        if (content.StartsWith('[') || content.StartsWith('{'))
        {
            var trimmed = StripInlineComment(content).Trim();
            var lineNo = _lineIndex + 1;
            var flow = ParseFlowValue(trimmed, lineNo);
            return flow;
        }

        if (TrySplitMappingEntry(content, out _, out _, out _))
        {
            return ParseBlockMapping(currentIndent);
        }

        if (IsBlockScalarHeader(StripInlineComment(content).Trim(), out var isFolded, out var chompMode, out var expIndent))
        {
            var lineNo = _lineIndex + 1;
            _lineIndex++;
            return StructuredNode.Scalar(ParseBlockScalar(currentIndent, isFolded, chompMode, expIndent), lineNo);
        }

        var scalarLine = _lineIndex + 1;
        _lineIndex++;
        return ParseScalar(StripInlineComment(content).Trim(), scalarLine);
    }

    private StructuredNode ParseBlockSequence(int seqIndent)
    {
        var items = new List<StructuredNode>();
        var startLine = _lineIndex + 1;

        while (_lineIndex < _lines.Length)
        {
            SkipEmptyAndComments();
            if (_lineIndex >= _lines.Length || IsDocMarker(_lines[_lineIndex], "..."))
            {
                break;
            }

            var line = _lines[_lineIndex];
            var currentIndent = CountIndent(line);
            if (currentIndent < seqIndent)
            {
                break;
            }

            if (currentIndent > seqIndent)
            {
                throw new ChangeLogParseException("Unexpected indentation in YAML sequence.", _filePath, _lineIndex + 1);
            }

            var content = line[currentIndent..];
            if (!IsSequenceItem(content))
            {
                break;
            }

            var itemLineNo = _lineIndex + 1;
            var afterDash = content.Length > 1 ? content[1..] : string.Empty;
            var spacesAfterDash = CountLeadingSpaces(afterDash);
            var itemContent = afterDash[spacesAfterDash..];
            var itemIndent = currentIndent + 1 + spacesAfterDash;

            // Handle anchor directly after '-'
            string? itemAnchor = null;
            if (TryExtractLeadingAnchor(itemContent, out var aName, out var restAfterAnchor))
            {
                itemAnchor = aName;
                itemContent = restAfterAnchor;
            }

            var stripped = StripInlineComment(itemContent).Trim();

            StructuredNode item;
            if (stripped.Length == 0)
            {
                _lineIndex++;
                SkipEmptyAndComments();
                if (_lineIndex < _lines.Length && CountIndent(_lines[_lineIndex]) > seqIndent)
                {
                    item = ParseNodeAtIndent(CountIndent(_lines[_lineIndex]));
                }
                else
                {
                    item = StructuredNode.NullNode;
                }
            }
            else if (IsBlockScalarHeader(stripped, out var folded, out var chomp, out var explicitIndent))
            {
                _lineIndex++;
                item = StructuredNode.Scalar(ParseBlockScalar(seqIndent, folded, chomp, explicitIndent), itemLineNo);
            }
            else if (stripped.StartsWith('[') || stripped.StartsWith('{'))
            {
                item = ParseFlowValue(itemContent.TrimStart(), itemLineNo);
            }
            else if (IsSequenceItem(itemContent))
            {
                // Nested sequence on same line: "- - a"
                _lines[_lineIndex] = new string(' ', itemIndent) + itemContent;
                item = ParseBlockSequence(itemIndent);
            }
            else if (TrySplitMappingEntry(itemContent, out _, out _, out _))
            {
                // Inline mapping item: "- key: value"
                _lines[_lineIndex] = new string(' ', itemIndent) + itemContent;
                item = ParseBlockMapping(itemIndent);
            }
            else
            {
                _lineIndex++;
                item = ParseScalar(stripped, itemLineNo);
            }

            if (itemAnchor is not null)
            {
                _anchors[itemAnchor] = item;
            }

            items.Add(item);
        }

        return StructuredNode.Array(items, startLine);
    }

    private StructuredNode ParseBlockMapping(int mapIndent)
    {
        var props = new List<KeyValuePair<string, StructuredNode>>();
        var startLine = _lineIndex + 1;

        while (_lineIndex < _lines.Length)
        {
            SkipEmptyAndComments();
            if (_lineIndex >= _lines.Length || IsDocMarker(_lines[_lineIndex], "..."))
            {
                break;
            }

            var line = _lines[_lineIndex];
            var currentIndent = CountIndent(line);
            if (currentIndent < mapIndent)
            {
                break;
            }

            if (currentIndent > mapIndent)
            {
                throw new ChangeLogParseException("Unexpected indentation in YAML mapping.", _filePath, _lineIndex + 1);
            }

            var content = line[currentIndent..];
            if (IsSequenceItem(content))
            {
                break;
            }

            if (!TrySplitMappingEntry(content, out var key, out var valueRaw, out var valueStartLine))
            {
                throw new ChangeLogParseException($"Invalid YAML mapping entry: '{content}'.", _filePath, _lineIndex + 1);
            }

            string? valAnchor = null;
            if (TryExtractLeadingAnchor(valueRaw, out var aName, out var afterAnchor))
            {
                valAnchor = aName;
                valueRaw = afterAnchor;
            }

            var strippedVal = StripInlineComment(valueRaw).Trim();
            StructuredNode valNode;

            if (strippedVal.Length == 0)
            {
                _lineIndex++;
                SkipEmptyAndComments();
                if (_lineIndex < _lines.Length)
                {
                    var nextIndent = CountIndent(_lines[_lineIndex]);
                    var nextContent = _lines[_lineIndex][nextIndent..];
                    if (nextIndent > mapIndent || (nextIndent == mapIndent && IsSequenceItem(nextContent)))
                    {
                        valNode = ParseNodeAtIndent(nextIndent);
                    }
                    else
                    {
                        valNode = StructuredNode.NullNode;
                    }
                }
                else
                {
                    valNode = StructuredNode.NullNode;
                }
            }
            else if (IsBlockScalarHeader(strippedVal, out var folded, out var chomp, out var explicitIndent))
            {
                _lineIndex++;
                valNode = StructuredNode.Scalar(ParseBlockScalar(mapIndent, folded, chomp, explicitIndent), valueStartLine);
            }
            else if (strippedVal.StartsWith('[') || strippedVal.StartsWith('{'))
            {
                valNode = ParseFlowValue(valueRaw.TrimStart(), valueStartLine);
            }
            else if (IsDoubleQuoted(strippedVal) || IsSingleQuoted(strippedVal))
            {
                valNode = ParseScalar(strippedVal, valueStartLine);
                _lineIndex++;
            }
            else
            {
                valNode = ParseScalar(strippedVal, valueStartLine);
                _lineIndex++;
            }

            if (valAnchor is not null)
            {
                _anchors[valAnchor] = valNode;
            }

            // Handle YAML merge key: <<
            if (key == "<<")
            {
                MergeInto(props, valNode);
            }
            else
            {
                SetOrAdd(props, key, valNode);
            }
        }

        return StructuredNode.Object(props, startLine);
    }

    private string ParseBlockScalar(int parentIndent, bool folded, char chomp, int? explicitIndent)
    {
        var rawLines = new List<string>();
        var contentIndent = explicitIndent.HasValue ? parentIndent + explicitIndent.Value : -1;

        while (_lineIndex < _lines.Length)
        {
            var line = _lines[_lineIndex];
            if (line.Length == 0 || AllSpaces(line))
            {
                rawLines.Add(string.Empty);
                _lineIndex++;
                continue;
            }

            var indent = CountIndent(line);
            if (contentIndent < 0)
            {
                if (indent <= parentIndent)
                {
                    break;
                }

                contentIndent = indent;
            }
            else if (indent < contentIndent)
            {
                break;
            }

            rawLines.Add(line.Length >= contentIndent ? line[contentIndent..] : string.Empty);
            _lineIndex++;
        }

        // Count trailing empty lines
        var trailingEmpty = 0;
        for (var i = rawLines.Count - 1; i >= 0 && rawLines[i].Length == 0; i--)
        {
            trailingEmpty++;
        }

        var contentCount = rawLines.Count - trailingEmpty;
        if (contentCount <= 0)
        {
            return chomp == '+' ? new string('\n', trailingEmpty) : string.Empty;
        }

        var sb = new StringBuilder();
        if (!folded)
        {
            for (var i = 0; i < contentCount; i++)
            {
                if (i > 0)
                {
                    sb.Append('\n');
                }

                sb.Append(rawLines[i]);
            }
        }
        else
        {
            for (var i = 0; i < contentCount; i++)
            {
                var cur = rawLines[i];
                if (i > 0)
                {
                    var prev = rawLines[i - 1];
                    if (prev.Length == 0 || cur.Length == 0)
                    {
                        sb.Append('\n');
                    }
                    else if (char.IsWhiteSpace(prev[0]) || char.IsWhiteSpace(cur[0]))
                    {
                        sb.Append('\n');
                    }
                    else
                    {
                        sb.Append(' ');
                    }
                }

                sb.Append(cur);
            }
        }

        switch (chomp)
        {
            case '-':
                break;
            case '+':
                sb.Append('\n');
                for (var i = 0; i < trailingEmpty; i++)
                {
                    sb.Append('\n');
                }

                break;
            default: // clip
                sb.Append('\n');
                break;
        }

        return sb.ToString();
    }

    private StructuredNode ParseFlowValue(string firstLineRest, int lineNo)
    {
        var sb = new StringBuilder();
        sb.Append(firstLineRest);
        var depth = 0;
        var inSingle = false;
        var inDouble = false;
        var escaped = false;
        var pos = 0;

        while (true)
        {
            var text = sb.ToString();
            for (; pos < text.Length; pos++)
            {
                var c = text[pos];
                if (escaped)
                {
                    escaped = false;
                    continue;
                }

                if (inDouble)
                {
                    if (c == '\\') escaped = true;
                    else if (c == '"') inDouble = false;
                    continue;
                }

                if (inSingle)
                {
                    if (c == '\'')
                    {
                        if (pos + 1 < text.Length && text[pos + 1] == '\'') pos++;
                        else inSingle = false;
                    }

                    continue;
                }

                if (c == '#')
                {
                    // Skip comment until newline
                    var nl = text.IndexOf('\n', pos);
                    if (nl < 0)
                    {
                        pos = text.Length;
                        break;
                    }

                    pos = nl;
                    continue;
                }

                if (c == '"') inDouble = true;
                else if (c == '\'') inSingle = true;
                else if (c is '[' or '{') depth++;
                else if (c is ']' or '}')
                {
                    depth--;
                    if (depth == 0)
                    {
                        _lineIndex++;
                        var flowSlice = text[..(pos + 1)];
                        var cursor = 0;
                        return ParseFlowNode(flowSlice, ref cursor, lineNo);
                    }
                }
            }

            _lineIndex++;
            if (_lineIndex >= _lines.Length)
            {
                throw new ChangeLogParseException("Unterminated YAML flow collection.", _filePath, lineNo);
            }

            sb.Append('\n');
            sb.Append(_lines[_lineIndex]);
        }
    }

    private StructuredNode ParseFlowNode(string s, ref int pos, int lineNo)
    {
        SkipFlowWsAndComments(s, ref pos);
        if (pos >= s.Length)
        {
            return StructuredNode.NullNode;
        }

        if (s[pos] == '&')
        {
            pos++;
            var start = pos;
            while (pos < s.Length && !char.IsWhiteSpace(s[pos]) && s[pos] is not ',' and not ']' and not '}' and not ':')
            {
                pos++;
            }

            var anchorName = s[start..pos];
            var target = ParseFlowNode(s, ref pos, lineNo);
            _anchors[anchorName] = target;
            return target;
        }

        if (s[pos] == '[')
        {
            pos++;
            var items = new List<StructuredNode>();
            while (true)
            {
                SkipFlowWsAndComments(s, ref pos);
                if (pos >= s.Length)
                {
                    throw new ChangeLogParseException("Unterminated YAML flow sequence.", _filePath, lineNo);
                }

                if (s[pos] == ']')
                {
                    pos++;
                    return StructuredNode.Array(items, lineNo);
                }

                items.Add(ParseFlowNode(s, ref pos, lineNo));
                SkipFlowWsAndComments(s, ref pos);
                if (pos < s.Length && s[pos] == ',')
                {
                    pos++;
                }
                else if (pos < s.Length && s[pos] == ']')
                {
                    pos++;
                    return StructuredNode.Array(items, lineNo);
                }
                else
                {
                    throw new ChangeLogParseException("Expected ',' or ']' in YAML flow sequence.", _filePath, lineNo);
                }
            }
        }

        if (s[pos] == '{')
        {
            pos++;
            var props = new List<KeyValuePair<string, StructuredNode>>();
            while (true)
            {
                SkipFlowWsAndComments(s, ref pos);
                if (pos >= s.Length)
                {
                    throw new ChangeLogParseException("Unterminated YAML flow mapping.", _filePath, lineNo);
                }

                if (s[pos] == '}')
                {
                    pos++;
                    return StructuredNode.Object(props, lineNo);
                }

                var keyNode = ParseFlowScalar(s, ref pos, stopAtColon: true, lineNo);
                var key = keyNode.AsString() ?? string.Empty;
                SkipFlowWsAndComments(s, ref pos);

                StructuredNode value;
                if (pos < s.Length && s[pos] == ':')
                {
                    pos++;
                    SkipFlowWsAndComments(s, ref pos);
                    value = (pos < s.Length && s[pos] is ',' or '}')
                        ? StructuredNode.NullNode
                        : ParseFlowNode(s, ref pos, lineNo);
                }
                else
                {
                    value = StructuredNode.NullNode;
                }

                if (key == "<<")
                {
                    MergeInto(props, value);
                }
                else
                {
                    SetOrAdd(props, key, value);
                }

                SkipFlowWsAndComments(s, ref pos);
                if (pos < s.Length && s[pos] == ',')
                {
                    pos++;
                }
                else if (pos < s.Length && s[pos] == '}')
                {
                    pos++;
                    return StructuredNode.Object(props, lineNo);
                }
                else
                {
                    throw new ChangeLogParseException("Expected ',' or '}' in YAML flow mapping.", _filePath, lineNo);
                }
            }
        }

        return ParseFlowScalar(s, ref pos, stopAtColon: false, lineNo);
    }

    private StructuredNode ParseFlowScalar(string s, ref int pos, bool stopAtColon, int lineNo)
    {
        SkipFlowWsAndComments(s, ref pos);
        if (pos >= s.Length)
        {
            return StructuredNode.NullNode;
        }

        if (s[pos] == '"')
        {
            var val = ReadDoubleQuoted(s, ref pos, lineNo);
            return StructuredNode.Scalar(val, lineNo);
        }

        if (s[pos] == '\'')
        {
            var val = ReadSingleQuoted(s, ref pos, lineNo);
            return StructuredNode.Scalar(val, lineNo);
        }

        var start = pos;
        while (pos < s.Length)
        {
            var c = s[pos];
            if (c is ',' or ']' or '}')
            {
                break;
            }

            if (stopAtColon && c == ':' && (pos + 1 >= s.Length || char.IsWhiteSpace(s[pos + 1]) || s[pos + 1] is ',' or '}'))
            {
                break;
            }

            pos++;
        }

        var token = s[start..pos].Trim();
        return ParseScalar(token, lineNo);
    }

    private StructuredNode ParseScalar(string token, int lineNo)
    {
        if (token.Length == 0)
        {
            return StructuredNode.NullNode;
        }

        if (token[0] == '*')
        {
            var aliasName = token[1..].Trim();
            if (_anchors.TryGetValue(aliasName, out var target))
            {
                return target;
            }

            throw new ChangeLogParseException($"Unknown YAML alias '*{aliasName}'.", _filePath, lineNo);
        }

        if (token[0] == '"')
        {
            var idx = 0;
            var val = ReadDoubleQuoted(token, ref idx, lineNo);
            return StructuredNode.Scalar(val, lineNo);
        }

        if (token[0] == '\'')
        {
            var idx = 0;
            var val = ReadSingleQuoted(token, ref idx, lineNo);
            return StructuredNode.Scalar(val, lineNo);
        }

        if (token is "null" or "Null" or "NULL" or "~")
        {
            return StructuredNode.NullNode;
        }

        if (token is "true" or "True" or "TRUE")
        {
            return StructuredNode.Boolean(true, lineNo);
        }

        if (token is "false" or "False" or "FALSE")
        {
            return StructuredNode.Boolean(false, lineNo);
        }

        if (LooksLikeNumber(token))
        {
            return StructuredNode.Number(token, lineNo);
        }

        return StructuredNode.Scalar(token, lineNo);
    }

    private string ReadDoubleQuoted(string s, ref int pos, int lineNo)
    {
        pos++; // skip opening "
        var sb = new StringBuilder();
        while (pos < s.Length)
        {
            var c = s[pos++];
            if (c == '"')
            {
                return sb.ToString();
            }

            if (c == '\\' && pos < s.Length)
            {
                var esc = s[pos++];
                switch (esc)
                {
                    case '"': sb.Append('"'); break;
                    case '\\': sb.Append('\\'); break;
                    case '/': sb.Append('/'); break;
                    case 'n': sb.Append('\n'); break;
                    case 'r': sb.Append('\r'); break;
                    case 't': sb.Append('\t'); break;
                    case '0': sb.Append('\0'); break;
                    case 'b': sb.Append('\b'); break;
                    case 'f': sb.Append('\f'); break;
                    case ' ': sb.Append(' '); break;
                    case 'u' when pos + 4 <= s.Length:
                        if (ushort.TryParse(s.AsSpan(pos, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var code))
                        {
                            sb.Append((char)code);
                            pos += 4;
                        }

                        break;
                    case 'x' when pos + 2 <= s.Length:
                        if (byte.TryParse(s.AsSpan(pos, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var b))
                        {
                            sb.Append((char)b);
                            pos += 2;
                        }

                        break;
                    default:
                        sb.Append(esc);
                        break;
                }
            }
            else
            {
                sb.Append(c);
            }
        }

        throw new ChangeLogParseException("Unterminated double-quoted YAML string.", _filePath, lineNo);
    }

    private string ReadSingleQuoted(string s, ref int pos, int lineNo)
    {
        pos++; // skip opening '
        var sb = new StringBuilder();
        while (pos < s.Length)
        {
            var c = s[pos++];
            if (c == '\'')
            {
                if (pos < s.Length && s[pos] == '\'')
                {
                    sb.Append('\'');
                    pos++;
                }
                else
                {
                    return sb.ToString();
                }
            }
            else
            {
                sb.Append(c);
            }
        }

        throw new ChangeLogParseException("Unterminated single-quoted YAML string.", _filePath, lineNo);
    }

    private bool TrySplitMappingEntry(string content, out string key, out string valueRaw, out int lineNo)
    {
        key = string.Empty;
        valueRaw = string.Empty;
        lineNo = _lineIndex + 1;

        if (content.Length == 0)
        {
            return false;
        }

        int colonIdx;
        if (content[0] == '"')
        {
            var pos = 0;
            key = ReadDoubleQuoted(content, ref pos, lineNo);
            while (pos < content.Length && content[pos] is ' ' or '\t') pos++;
            if (pos >= content.Length || content[pos] != ':') return false;
            colonIdx = pos;
        }
        else if (content[0] == '\'')
        {
            var pos = 0;
            key = ReadSingleQuoted(content, ref pos, lineNo);
            while (pos < content.Length && content[pos] is ' ' or '\t') pos++;
            if (pos >= content.Length || content[pos] != ':') return false;
            colonIdx = pos;
        }
        else
        {
            colonIdx = FindPlainMappingColon(content);
            if (colonIdx < 0)
            {
                return false;
            }

            key = content[..colonIdx].Trim();
        }

        valueRaw = colonIdx + 1 < content.Length ? content[(colonIdx + 1)..] : string.Empty;
        return true;
    }

    private static int FindPlainMappingColon(string content)
    {
        var inSingle = false;
        var inDouble = false;
        var escaped = false;

        for (var i = 0; i < content.Length; i++)
        {
            var c = content[i];
            if (escaped)
            {
                escaped = false;
                continue;
            }

            if (inDouble)
            {
                if (c == '\\') escaped = true;
                else if (c == '"') inDouble = false;
                continue;
            }

            if (inSingle)
            {
                if (c == '\'') inSingle = false;
                continue;
            }

            if (c == '#')
            {
                return -1;
            }

            if (c == '"') inDouble = true;
            else if (c == '\'') inSingle = true;
            else if (c == ':' && (i + 1 >= content.Length || content[i + 1] is ' ' or '\t'))
            {
                return i;
            }
        }

        return -1;
    }

    private static bool TryExtractLeadingAnchor(string raw, out string anchorName, out string rest)
    {
        anchorName = string.Empty;
        rest = raw;
        var trimmed = raw.TrimStart();
        if (trimmed.Length == 0 || trimmed[0] != '&')
        {
            return false;
        }

        var idx = 1;
        while (idx < trimmed.Length && !char.IsWhiteSpace(trimmed[idx]))
        {
            idx++;
        }

        if (idx == 1)
        {
            return false;
        }

        anchorName = trimmed[1..idx];
        rest = trimmed[idx..];
        return true;
    }

    private static bool IsBlockScalarHeader(string token, out bool folded, out char chomp, out int? explicitIndent)
    {
        folded = false;
        chomp = ' '; // clip
        explicitIndent = null;

        if (token.Length == 0 || (token[0] != '|' && token[0] != '>'))
        {
            return false;
        }

        folded = token[0] == '>';
        var i = 1;
        while (i < token.Length)
        {
            var c = token[i++];
            if (c is '-' or '+')
            {
                chomp = c;
            }
            else if (c is >= '1' and <= '9')
            {
                explicitIndent = c - '0';
            }
            else
            {
                return false;
            }
        }

        return true;
    }

    private static string StripInlineComment(string raw)
    {
        var inSingle = false;
        var inDouble = false;
        var escaped = false;

        for (var i = 0; i < raw.Length; i++)
        {
            var c = raw[i];
            if (escaped)
            {
                escaped = false;
                continue;
            }

            if (inDouble)
            {
                if (c == '\\') escaped = true;
                else if (c == '"') inDouble = false;
                continue;
            }

            if (inSingle)
            {
                if (c == '\'')
                {
                    if (i + 1 < raw.Length && raw[i + 1] == '\'') i++;
                    else inSingle = false;
                }

                continue;
            }

            if (c == '"') inDouble = true;
            else if (c == '\'') inSingle = true;
            else if (c == '#' && (i == 0 || char.IsWhiteSpace(raw[i - 1])))
            {
                return raw[..i];
            }
        }

        return raw;
    }

    private static void SkipFlowWsAndComments(string s, ref int pos)
    {
        while (pos < s.Length)
        {
            if (char.IsWhiteSpace(s[pos]))
            {
                pos++;
            }
            else if (s[pos] == '#')
            {
                while (pos < s.Length && s[pos] != '\n') pos++;
            }
            else
            {
                break;
            }
        }
    }

    private void SkipEmptyAndComments()
    {
        while (_lineIndex < _lines.Length)
        {
            var trimmed = _lines[_lineIndex].TrimStart();
            if (trimmed.Length == 0 || trimmed[0] == '#')
            {
                _lineIndex++;
                continue;
            }

            break;
        }
    }

    private void SkipEmptyCommentsAndDirectives()
    {
        while (_lineIndex < _lines.Length)
        {
            var trimmed = _lines[_lineIndex].TrimStart();
            if (trimmed.Length == 0 || trimmed[0] == '#' || trimmed[0] == '%')
            {
                _lineIndex++;
                continue;
            }

            break;
        }
    }

    private static bool IsDocMarker(string line, string marker)
    {
        var trimmed = line.TrimEnd();
        return trimmed == marker || (trimmed.StartsWith(marker, StringComparison.Ordinal) && trimmed.Length > marker.Length && char.IsWhiteSpace(trimmed[marker.Length]));
    }

    private static bool IsSequenceItem(string content) =>
        content == "-" || (content.Length > 1 && content[0] == '-' && content[1] is ' ' or '\t');

    private static bool IsDoubleQuoted(string s) => s.Length >= 2 && s[0] == '"' && s[^1] == '"';
    private static bool IsSingleQuoted(string s) => s.Length >= 2 && s[0] == '\'' && s[^1] == '\'';

    private static int CountIndent(string line)
    {
        var count = 0;
        while (count < line.Length && line[count] == ' ')
        {
            count++;
        }

        return count;
    }

    private static int CountLeadingSpaces(string text)
    {
        var count = 0;
        while (count < text.Length && text[count] is ' ' or '\t')
        {
            count++;
        }

        return count;
    }

    private static bool AllSpaces(string text)
    {
        foreach (var c in text)
        {
            if (c is not ' ' and not '\t') return false;
        }

        return true;
    }

    private static bool LooksLikeNumber(string s) =>
        long.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out _) ||
        double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out _);

    private static void MergeInto(List<KeyValuePair<string, StructuredNode>> target, StructuredNode source)
    {
        if (source.Kind == StructuredNodeKind.Object && source.Properties is not null)
        {
            foreach (var kvp in source.Properties)
            {
                if (!target.Any(p => string.Equals(p.Key, kvp.Key, StringComparison.Ordinal)))
                {
                    target.Add(kvp);
                }
            }
        }
        else if (source.Kind == StructuredNodeKind.Array && source.Items is not null)
        {
            foreach (var item in source.Items)
            {
                MergeInto(target, item);
            }
        }
    }

    private static void SetOrAdd(List<KeyValuePair<string, StructuredNode>> target, string key, StructuredNode value)
    {
        for (var i = 0; i < target.Count; i++)
        {
            if (string.Equals(target[i].Key, key, StringComparison.Ordinal))
            {
                target[i] = new KeyValuePair<string, StructuredNode>(key, value);
                return;
            }
        }

        target.Add(new KeyValuePair<string, StructuredNode>(key, value));
    }
}
