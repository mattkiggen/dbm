using System.Buffers;
using System.Collections.Frozen;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using DotSchema.Core.Exceptions;
using DotSchema.Parsers.Common;

namespace DotSchema.Parsers.Yaml;

/// <summary>
/// Custom zero-reflection, Native AOT compatible YAML 1.2 subset parser.
/// Supports block/flow mappings and sequences, multiline | and > scalars with chomping,
/// anchors (&amp;), aliases (*), merge keys (&lt;&lt;), comments, single/double-quoted and plain scalars.
/// Zero-copy line-slice design over the original input string.
/// </summary>
internal sealed class AotYamlParser
{
    private static readonly SearchValues<char> NewLineChars = SearchValues.Create("\r\n");
    private static readonly SearchValues<char> CommentOrQuoteChars = SearchValues.Create("#'\"");
    private static readonly SearchValues<char> MappingColonSpecials = SearchValues.Create(":#'\"");

    private static readonly FrozenSet<string> CommonKeys = new[]
    {
        "databaseChangeLog", "changeSet", "id", "author", "logicalFilePath", "objectQuotingStrategy",
        "context", "contextFilter", "labels", "dbms", "comment", "runAlways", "runOnChange",
        "failOnError", "runInTransaction", "ignore", "onValidationFail", "runOrder", "created",
        "runWith", "validCheckSum", "validCheckSums", "preConditions", "changes", "rollback",
        "rollbacks", "modifySql", "property", "include", "includeAll", "prepend", "append",
        "replace", "regExpReplace", "applyToRollback", "onFail", "onError", "onSqlOutput",
        "onFailMessage", "onErrorMessage", "createTable", "dropTable", "renameTable",
        "setTableRemarks", "addColumn", "dropColumn", "renameColumn", "modifyDataType",
        "addAutoIncrement", "addDefaultValue", "dropDefaultValue", "addNotNullConstraint",
        "dropNotNullConstraint", "setColumnRemarks", "mergeColumns", "addPrimaryKey",
        "dropPrimaryKey", "addForeignKeyConstraint", "dropForeignKeyConstraint",
        "dropAllForeignKeyConstraints", "addUniqueConstraint", "dropUniqueConstraint",
        "addCheckConstraint", "dropCheckConstraint", "createIndex", "dropIndex", "createView",
        "dropView", "renameView", "createSequence", "dropSequence", "alterSequence",
        "renameSequence", "createProcedure", "dropProcedure", "createTrigger", "dropTrigger",
        "createFunction", "dropFunction", "createPackage", "createPackageBody", "dropPackage",
        "dropPackageBody", "insert", "update", "delete", "loadData", "loadUpdateData", "sql",
        "sqlFile", "empty", "stop", "output", "tagDatabase", "executeCommand", "customChange",
        "addLookupTable", "tableName", "schemaName", "catalogName", "tablespace", "remarks",
        "columns", "column", "name", "type", "constraints", "primaryKey", "primaryKeyName",
        "nullable", "unique", "uniqueConstraintName", "foreignKeyName", "references",
        "defaultValue", "defaultValueNumeric", "defaultValueBoolean", "defaultValueDate",
        "defaultValueComputed", "defaultValueSequenceNext", "value", "valueNumeric",
        "valueBoolean", "valueDate", "valueComputed", "indexName", "splitStatements",
        "stripComments", "endDelimiter", "path", "file", "relativeToChangelogFile",
        "encoding", "where", "whereParams", "param", "params", "args", "arg",
        "columnName", "columnNames", "oldColumnName", "newColumnName", "oldTableName",
        "newTableName", "columnDataType", "newDataType", "constraintName", "autoIncrement",
        "startWith", "incrementBy", "cascadeConstraints", "selectQuery", "viewName",
        "sequenceName", "separator", "quoteChar", "commentLineStartsWith", "errorIfMissing",
        "errorIfMissingOrEmpty", "global", "minDepth", "maxDepth", "endsWithFilter",
        "resourceFilter", "resourceComparator", "expectedResult", "expectedRows",
        "strategy", "className", "message", "target", "tag", "executable", "os", "timeout",
        "globalArgs", "stages", "actions", "endStage", "command", "cmd", "if", "cmdArgs"
    }.ToFrozenSet(StringComparer.Ordinal);

    private static readonly FrozenSet<string>.AlternateLookup<ReadOnlySpan<char>> CommonKeysLookup =
        CommonKeys.GetAlternateLookup<ReadOnlySpan<char>>();

    private readonly struct LineSlice(int start, int length)
    {
        public readonly int Start = start;
        public readonly int Length = length;
    }

    private readonly string _content;
    private readonly LineSlice[] _lines;
    private readonly int _lineCount;
    private readonly string? _filePath;
    private Dictionary<string, StructuredNode>? _anchors;
    private StringBuilder? _reusableSb;
    private int _lineIndex;

    private AotYamlParser(string content, string? filePath)
    {
        _content = content;
        _filePath = filePath;

        var span = content.AsSpan();
        var pos = (span.Length > 0 && span[0] == '\uFEFF') ? 1 : 0;

        var estimatedLines = Math.Clamp((span.Length - pos) / 28, 16, 1_000_000);
        var slices = new LineSlice[estimatedLines];
        var count = 0;

        while (true)
        {
            var rem = span[pos..];
            var rel = rem.IndexOfAny(NewLineChars);
            if (rel < 0)
            {
                if (count == slices.Length)
                {
                    Array.Resize(ref slices, slices.Length * 2);
                }

                slices[count++] = new LineSlice(pos, rem.Length);
                break;
            }

            if (count == slices.Length)
            {
                Array.Resize(ref slices, slices.Length * 2);
            }

            slices[count++] = new LineSlice(pos, rel);
            pos += rel;
            if (span[pos] == '\r' && pos + 1 < span.Length && span[pos + 1] == '\n')
            {
                pos += 2;
            }
            else
            {
                pos += 1;
            }
        }

        _lines = slices;
        _lineCount = count;
        _lineIndex = 0;
    }

    public static StructuredNode Parse(string content, string? filePath = null)
    {
        var parser = new AotYamlParser(content ?? string.Empty, filePath);
        return parser.ParseDocument();
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private ReadOnlySpan<char> GetLine(int index)
    {
        var s = _lines[index];
        return _content.AsSpan(s.Start, s.Length);
    }

    private StringBuilder GetReusableBuilder()
    {
        var sb = _reusableSb ??= new StringBuilder(128);
        sb.Clear();
        return sb;
    }

    private void SetAnchor(string name, StructuredNode node)
    {
        (_anchors ??= new Dictionary<string, StructuredNode>(StringComparer.Ordinal))[name] = node;
    }

    private StructuredNode ParseDocument()
    {
        SkipEmptyCommentsAndDirectives();
        if (_lineIndex < _lineCount && IsDocMarker(GetLine(_lineIndex), "---"))
        {
            _lineIndex++;
            SkipEmptyCommentsAndDirectives();
        }

        if (_lineIndex >= _lineCount || IsDocMarker(GetLine(_lineIndex), "..."))
        {
            return StructuredNode.NullNode;
        }

        var indent = CountIndent(GetLine(_lineIndex));
        var result = ParseNodeAtIndent(indent);

        SkipEmptyCommentsAndDirectives();
        if (_lineIndex < _lineCount && IsDocMarker(GetLine(_lineIndex), "..."))
        {
            _lineIndex++;
        }

        return result;
    }

    private StructuredNode ParseNodeAtIndent(int indent)
    {
        SkipEmptyAndComments();
        if (_lineIndex >= _lineCount || IsDocMarker(GetLine(_lineIndex), "..."))
        {
            return StructuredNode.NullNode;
        }

        var line = GetLine(_lineIndex);
        var currentIndent = CountIndent(line);
        if (currentIndent < indent)
        {
            return StructuredNode.NullNode;
        }

        var content = line[currentIndent..];

        // Handle top-level anchor/alias on standalone line
        if (content.Length > 0 && content[0] == '&' && TryExtractLeadingAnchor(content, out var anchorSpan, out var afterAnchor))
        {
            var anchorName = anchorSpan.ToString();
            var trimmedAfter = StripInlineComment(afterAnchor).Trim();
            if (trimmedAfter.IsEmpty)
            {
                _lineIndex++;
                SkipEmptyAndComments();
                var anchored = _lineIndex < _lineCount && CountIndent(GetLine(_lineIndex)) >= currentIndent
                    ? ParseNodeAtIndent(CountIndent(GetLine(_lineIndex)))
                    : StructuredNode.NullNode;
                SetAnchor(anchorName, anchored);
                return anchored;
            }

            if (IsBlockScalarHeader(trimmedAfter, out var folded, out var chomp, out var explicitIndent))
            {
                var lineNo = _lineIndex + 1;
                _lineIndex++;
                var block = StructuredNode.Scalar(ParseBlockScalar(currentIndent, folded, chomp, explicitIndent), lineNo);
                SetAnchor(anchorName, block);
                return block;
            }

            if (trimmedAfter[0] is '[' or '{')
            {
                var flowNode = ParseFlowValue(trimmedAfter, _lineIndex + 1);
                SetAnchor(anchorName, flowNode);
                return flowNode;
            }

            var scalarNode = ParseScalar(trimmedAfter, _lineIndex + 1);
            SetAnchor(anchorName, scalarNode);
            _lineIndex++;
            return scalarNode;
        }

        if (IsSequenceItem(content))
        {
            return ParseBlockSequence(currentIndent);
        }

        if (content.Length > 0 && content[0] is '[' or '{')
        {
            var trimmed = StripInlineComment(content).Trim();
            return ParseFlowValue(trimmed, _lineIndex + 1);
        }

        var contentStartOffset = _lines[_lineIndex].Start + currentIndent;
        if (TrySplitMappingEntry(content, out _, out _, out _))
        {
            return ParseBlockMapping(currentIndent, hasFirstLineOverride: false, firstOverrideStart: contentStartOffset, firstOverrideLength: content.Length);
        }

        var strippedContent = StripInlineComment(content).Trim();
        if (IsBlockScalarHeader(strippedContent, out var isFolded, out var chompMode, out var expIndent))
        {
            var lineNo = _lineIndex + 1;
            _lineIndex++;
            return StructuredNode.Scalar(ParseBlockScalar(currentIndent, isFolded, chompMode, expIndent), lineNo);
        }

        var scalarLine = _lineIndex + 1;
        _lineIndex++;
        return ParseScalar(strippedContent, scalarLine);
    }

    private StructuredNode ParseBlockSequence(int seqIndent, bool hasFirstLineOverride = false, int firstOverrideStart = 0, int firstOverrideLength = 0)
    {
        var items = new List<StructuredNode>();
        var startLine = _lineIndex + 1;
        var useOverride = hasFirstLineOverride;

        while (_lineIndex < _lineCount)
        {
            ReadOnlySpan<char> line;
            int currentIndent;
            ReadOnlySpan<char> content;
            int contentAbsStart;

            if (useOverride)
            {
                useOverride = false;
                currentIndent = seqIndent;
                content = _content.AsSpan(firstOverrideStart, firstOverrideLength);
                contentAbsStart = firstOverrideStart;
            }
            else
            {
                SkipEmptyAndComments();
                if (_lineIndex >= _lineCount || IsDocMarker(GetLine(_lineIndex), "..."))
                {
                    break;
                }

                line = GetLine(_lineIndex);
                currentIndent = CountIndent(line);
                if (currentIndent < seqIndent)
                {
                    break;
                }

                if (currentIndent > seqIndent)
                {
                    throw new ChangeLogParseException("Unexpected indentation in YAML sequence.", _filePath, _lineIndex + 1);
                }

                content = line[currentIndent..];
                contentAbsStart = _lines[_lineIndex].Start + currentIndent;
            }

            if (!IsSequenceItem(content))
            {
                break;
            }

            var itemLineNo = _lineIndex + 1;
            var afterDashOffset = 1;
            var afterDash = content.Length > 1 ? content[1..] : default;
            var spacesAfterDash = CountLeadingSpaces(afterDash);
            var itemContent = afterDash[spacesAfterDash..];
            var itemContentAbsStart = contentAbsStart + afterDashOffset + spacesAfterDash;
            var itemIndent = currentIndent + 1 + spacesAfterDash;

            // Handle anchor directly after '-'
            string? itemAnchor = null;
            var trimmedLead = itemContent.TrimStart();
            if (trimmedLead.Length > 0 && trimmedLead[0] == '&' && TryExtractLeadingAnchor(itemContent, out var aSpan, out var restAfterAnchor))
            {
                itemAnchor = aSpan.ToString();
                var consumed = itemContent.Length - restAfterAnchor.Length;
                itemContentAbsStart += consumed;
                itemContent = restAfterAnchor;
            }

            var stripped = StripInlineComment(itemContent).Trim();

            StructuredNode item;
            if (stripped.IsEmpty)
            {
                _lineIndex++;
                SkipEmptyAndComments();
                if (_lineIndex < _lineCount && CountIndent(GetLine(_lineIndex)) > seqIndent)
                {
                    item = ParseNodeAtIndent(CountIndent(GetLine(_lineIndex)));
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
            else if (stripped[0] is '[' or '{')
            {
                item = ParseFlowValue(itemContent.TrimStart(), itemLineNo);
            }
            else if (IsSequenceItem(itemContent))
            {
                item = ParseBlockSequence(itemIndent, hasFirstLineOverride: true, itemContentAbsStart, itemContent.Length);
            }
            else if (TrySplitMappingEntry(itemContent, out _, out _, out _))
            {
                item = ParseBlockMapping(itemIndent, hasFirstLineOverride: true, itemContentAbsStart, itemContent.Length);
            }
            else
            {
                _lineIndex++;
                item = ParseScalar(stripped, itemLineNo);
            }

            if (itemAnchor is not null)
            {
                SetAnchor(itemAnchor, item);
            }

            items.Add(item);
        }

        return StructuredNode.Array(items, startLine);
    }

    private StructuredNode ParseBlockMapping(int mapIndent, bool hasFirstLineOverride = false, int firstOverrideStart = 0, int firstOverrideLength = 0)
    {
        var props = new List<KeyValuePair<string, StructuredNode>>(6);
        var startLine = _lineIndex + 1;
        var useOverride = hasFirstLineOverride;

        while (_lineIndex < _lineCount)
        {
            ReadOnlySpan<char> content;
            if (useOverride)
            {
                useOverride = false;
                content = _content.AsSpan(firstOverrideStart, firstOverrideLength);
            }
            else
            {
                SkipEmptyAndComments();
                if (_lineIndex >= _lineCount || IsDocMarker(GetLine(_lineIndex), "..."))
                {
                    break;
                }

                var line = GetLine(_lineIndex);
                var currentIndent = CountIndent(line);
                if (currentIndent < mapIndent)
                {
                    break;
                }

                if (currentIndent > mapIndent)
                {
                    throw new ChangeLogParseException("Unexpected indentation in YAML mapping.", _filePath, _lineIndex + 1);
                }

                content = line[currentIndent..];
            }

            if (IsSequenceItem(content))
            {
                break;
            }

            if (!TrySplitMappingEntry(content, out var key, out var valueRaw, out var valueStartLine))
            {
                throw new ChangeLogParseException($"Invalid YAML mapping entry: '{content.ToString()}'.", _filePath, _lineIndex + 1);
            }

            string? valAnchor = null;
            var trimmedValLead = valueRaw.TrimStart();
            if (trimmedValLead.Length > 0 && trimmedValLead[0] == '&' && TryExtractLeadingAnchor(valueRaw, out var aSpan, out var afterAnchor))
            {
                valAnchor = aSpan.ToString();
                valueRaw = afterAnchor;
            }

            var strippedVal = StripInlineComment(valueRaw).Trim();
            StructuredNode valNode;

            if (strippedVal.IsEmpty)
            {
                _lineIndex++;
                SkipEmptyAndComments();
                if (_lineIndex < _lineCount)
                {
                    var nextLine = GetLine(_lineIndex);
                    var nextIndent = CountIndent(nextLine);
                    var nextContent = nextLine[nextIndent..];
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
            else if (strippedVal[0] is '[' or '{')
            {
                valNode = ParseFlowValue(valueRaw.TrimStart(), valueStartLine);
            }
            else
            {
                valNode = ParseScalar(strippedVal, valueStartLine);
                _lineIndex++;
            }

            if (valAnchor is not null)
            {
                SetAnchor(valAnchor, valNode);
            }

            // Handle YAML merge key: <<
            if (key.Length == 2 && key[0] == '<' && key[1] == '<')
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
        var rawSlices = new List<LineSlice>(8);
        var contentIndent = explicitIndent.HasValue ? parentIndent + explicitIndent.Value : -1;

        while (_lineIndex < _lineCount)
        {
            var line = GetLine(_lineIndex);
            if (line.IsEmpty || AllSpaces(line))
            {
                rawSlices.Add(new LineSlice(0, 0));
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

            var slice = _lines[_lineIndex];
            if (slice.Length >= contentIndent)
            {
                rawSlices.Add(new LineSlice(slice.Start + contentIndent, slice.Length - contentIndent));
            }
            else
            {
                rawSlices.Add(new LineSlice(0, 0));
            }

            _lineIndex++;
        }

        // Count trailing empty lines
        var trailingEmpty = 0;
        for (var i = rawSlices.Count - 1; i >= 0 && rawSlices[i].Length == 0; i--)
        {
            trailingEmpty++;
        }

        var contentCount = rawSlices.Count - trailingEmpty;
        if (contentCount <= 0)
        {
            return chomp == '+' ? new string('\n', trailingEmpty) : string.Empty;
        }

        var sb = GetReusableBuilder();
        if (!folded)
        {
            for (var i = 0; i < contentCount; i++)
            {
                if (i > 0)
                {
                    sb.Append('\n');
                }

                var s = rawSlices[i];
                if (s.Length > 0)
                {
                    sb.Append(_content.AsSpan(s.Start, s.Length));
                }
            }
        }
        else
        {
            for (var i = 0; i < contentCount; i++)
            {
                var s = rawSlices[i];
                var cur = s.Length > 0 ? _content.AsSpan(s.Start, s.Length) : default;
                if (i > 0)
                {
                    var ps = rawSlices[i - 1];
                    var prev = ps.Length > 0 ? _content.AsSpan(ps.Start, ps.Length) : default;
                    if (prev.IsEmpty || cur.IsEmpty)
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

    private StructuredNode ParseFlowValue(ReadOnlySpan<char> firstLineRest, int lineNo)
    {
        var depth = 0;
        var inSingle = false;
        var inDouble = false;
        var escaped = false;

        // Fast path: single-line flow value (common case)
        for (var i = 0; i < firstLineRest.Length; i++)
        {
            var c = firstLineRest[i];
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
                    if (i + 1 < firstLineRest.Length && firstLineRest[i + 1] == '\'') i++;
                    else inSingle = false;
                }

                continue;
            }

            if (c == '#') break;
            if (c == '"') inDouble = true;
            else if (c == '\'') inSingle = true;
            else if (c is '[' or '{') depth++;
            else if (c is ']' or '}')
            {
                depth--;
                if (depth == 0)
                {
                    _lineIndex++;
                    var cursor = 0;
                    return ParseFlowNode(firstLineRest[..(i + 1)], ref cursor, lineNo);
                }
            }
        }

        // Slow path: multiline flow collection
        var sb = GetReusableBuilder();
        sb.Append(firstLineRest);
        depth = 0;
        inSingle = false;
        inDouble = false;
        escaped = false;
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
                        var cursor = 0;
                        return ParseFlowNode(text.AsSpan(0, pos + 1), ref cursor, lineNo);
                    }
                }
            }

            _lineIndex++;
            if (_lineIndex >= _lineCount)
            {
                throw new ChangeLogParseException("Unterminated YAML flow collection.", _filePath, lineNo);
            }

            sb.Append('\n');
            sb.Append(GetLine(_lineIndex));
        }
    }

    private StructuredNode ParseFlowNode(ReadOnlySpan<char> s, ref int pos, int lineNo)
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

            var anchorName = s[start..pos].ToString();
            var target = ParseFlowNode(s, ref pos, lineNo);
            SetAnchor(anchorName, target);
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
                    SetOrAdd(props, InternKey(key.AsSpan()), value);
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

    private StructuredNode ParseFlowScalar(ReadOnlySpan<char> s, ref int pos, bool stopAtColon, int lineNo)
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

    private StructuredNode ParseScalar(ReadOnlySpan<char> token, int lineNo)
    {
        if (token.IsEmpty)
        {
            return StructuredNode.NullNode;
        }

        var first = token[0];
        if (first == '*')
        {
            var aliasName = token[1..].Trim().ToString();
            if (_anchors is not null && _anchors.TryGetValue(aliasName, out var target))
            {
                return target;
            }

            throw new ChangeLogParseException($"Unknown YAML alias '*{aliasName}'.", _filePath, lineNo);
        }

        if (first == '"')
        {
            var idx = 0;
            var val = ReadDoubleQuoted(token, ref idx, lineNo);
            return StructuredNode.Scalar(val, lineNo);
        }

        if (first == '\'')
        {
            var idx = 0;
            var val = ReadSingleQuoted(token, ref idx, lineNo);
            return StructuredNode.Scalar(val, lineNo);
        }

        if (first == '~' && token.Length == 1)
        {
            return StructuredNode.NullNode;
        }

        if (token.Length == 4)
        {
            if (token.Equals("true", StringComparison.Ordinal) ||
                token.Equals("True", StringComparison.Ordinal) ||
                token.Equals("TRUE", StringComparison.Ordinal))
            {
                return StructuredNode.TrueNode;
            }

            if (token.Equals("null", StringComparison.Ordinal) ||
                token.Equals("Null", StringComparison.Ordinal) ||
                token.Equals("NULL", StringComparison.Ordinal))
            {
                return StructuredNode.NullNode;
            }
        }
        else if (token.Length == 5)
        {
            if (token.Equals("false", StringComparison.Ordinal) ||
                token.Equals("False", StringComparison.Ordinal) ||
                token.Equals("FALSE", StringComparison.Ordinal))
            {
                return StructuredNode.FalseNode;
            }
        }

        if ((char.IsAsciiDigit(first) || first is '-' or '+' or '.') && LooksLikeNumber(token))
        {
            return StructuredNode.Number(token.ToString(), lineNo);
        }

        return StructuredNode.Scalar(token.ToString(), lineNo);
    }

    private string ReadDoubleQuoted(ReadOnlySpan<char> s, ref int pos, int lineNo)
    {
        pos++; // skip opening "
        var start = pos;
        var rel = s[pos..].IndexOfAny('"', '\\');
        if (rel < 0)
        {
            throw new ChangeLogParseException("Unterminated double-quoted YAML string.", _filePath, lineNo);
        }

        var hit = pos + rel;
        if (s[hit] == '"')
        {
            // Fast path: no backslash escapes
            pos = hit + 1;
            return hit == start ? string.Empty : s[start..hit].ToString();
        }

        var sb = GetReusableBuilder();
        sb.Append(s[start..hit]);
        pos = hit;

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
                        if (ushort.TryParse(s.Slice(pos, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var code))
                        {
                            sb.Append((char)code);
                            pos += 4;
                        }

                        break;
                    case 'x' when pos + 2 <= s.Length:
                        if (byte.TryParse(s.Slice(pos, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var b))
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

    private string ReadSingleQuoted(ReadOnlySpan<char> s, ref int pos, int lineNo)
    {
        pos++; // skip opening '
        var start = pos;
        var rel = s[pos..].IndexOf('\'');
        if (rel < 0)
        {
            throw new ChangeLogParseException("Unterminated single-quoted YAML string.", _filePath, lineNo);
        }

        var hit = pos + rel;
        if (hit + 1 >= s.Length || s[hit + 1] != '\'')
        {
            // Fast path: no escaped ''
            pos = hit + 1;
            return hit == start ? string.Empty : s[start..hit].ToString();
        }

        var sb = GetReusableBuilder();
        sb.Append(s[start..hit]);
        pos = hit;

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

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static string InternKey(ReadOnlySpan<char> key) =>
        CommonKeysLookup.TryGetValue(key, out var canonical) ? canonical : key.ToString();

    private bool TrySplitMappingEntry(ReadOnlySpan<char> content, out string key, out ReadOnlySpan<char> valueRaw, out int lineNo)
    {
        key = string.Empty;
        valueRaw = default;
        lineNo = _lineIndex + 1;

        if (content.IsEmpty)
        {
            return false;
        }

        int colonIdx;
        var first = content[0];
        if (first == '"')
        {
            var pos = 0;
            var rawKey = ReadDoubleQuoted(content, ref pos, lineNo);
            while (pos < content.Length && content[pos] is ' ' or '\t') pos++;
            if (pos >= content.Length || content[pos] != ':') return false;
            colonIdx = pos;
            key = InternKey(rawKey.AsSpan());
        }
        else if (first == '\'')
        {
            var pos = 0;
            var rawKey = ReadSingleQuoted(content, ref pos, lineNo);
            while (pos < content.Length && content[pos] is ' ' or '\t') pos++;
            if (pos >= content.Length || content[pos] != ':') return false;
            colonIdx = pos;
            key = InternKey(rawKey.AsSpan());
        }
        else
        {
            colonIdx = FindPlainMappingColon(content);
            if (colonIdx < 0)
            {
                return false;
            }

            key = InternKey(content[..colonIdx].Trim());
        }

        valueRaw = colonIdx + 1 < content.Length ? content[(colonIdx + 1)..] : default;
        return true;
    }

    private static int FindPlainMappingColon(ReadOnlySpan<char> content)
    {
        var rel = content.IndexOfAny(MappingColonSpecials);
        if (rel < 0)
        {
            return -1;
        }

        // Fast path: first special char is ':' followed by space, tab, or EOL
        if (content[rel] == ':' && (rel + 1 >= content.Length || content[rel + 1] is ' ' or '\t'))
        {
            return rel;
        }

        var inSingle = false;
        var inDouble = false;
        var escaped = false;

        for (var i = rel; i < content.Length; i++)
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

    private static bool TryExtractLeadingAnchor(ReadOnlySpan<char> raw, out ReadOnlySpan<char> anchorName, out ReadOnlySpan<char> rest)
    {
        var trimmed = raw.TrimStart();
        if (trimmed.IsEmpty || trimmed[0] != '&')
        {
            anchorName = default;
            rest = raw;
            return false;
        }

        var idx = 1;
        while (idx < trimmed.Length && !char.IsWhiteSpace(trimmed[idx]))
        {
            idx++;
        }

        if (idx == 1)
        {
            anchorName = default;
            rest = raw;
            return false;
        }

        anchorName = trimmed[1..idx];
        rest = trimmed[idx..];
        return true;
    }

    private static bool IsBlockScalarHeader(ReadOnlySpan<char> token, out bool folded, out char chomp, out int? explicitIndent)
    {
        folded = false;
        chomp = ' '; // clip
        explicitIndent = null;

        if (token.IsEmpty || (token[0] != '|' && token[0] != '>'))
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

    private static ReadOnlySpan<char> StripInlineComment(ReadOnlySpan<char> raw)
    {
        var rel = raw.IndexOfAny(CommentOrQuoteChars);
        if (rel < 0)
        {
            return raw;
        }

        var inSingle = false;
        var inDouble = false;
        var escaped = false;

        for (var i = rel; i < raw.Length; i++)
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

    private static void SkipFlowWsAndComments(ReadOnlySpan<char> s, ref int pos)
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
        while (_lineIndex < _lineCount)
        {
            var trimmed = GetLine(_lineIndex).TrimStart();
            if (trimmed.IsEmpty || trimmed[0] == '#')
            {
                _lineIndex++;
                continue;
            }

            break;
        }
    }

    private void SkipEmptyCommentsAndDirectives()
    {
        while (_lineIndex < _lineCount)
        {
            var trimmed = GetLine(_lineIndex).TrimStart();
            if (trimmed.IsEmpty || trimmed[0] == '#' || trimmed[0] == '%')
            {
                _lineIndex++;
                continue;
            }

            break;
        }
    }

    private static bool IsDocMarker(ReadOnlySpan<char> line, ReadOnlySpan<char> marker)
    {
        if (line.Length < 3 || line[0] != marker[0])
        {
            return false;
        }

        var trimmed = line.TrimEnd();
        return trimmed.Equals(marker, StringComparison.Ordinal) ||
               (trimmed.StartsWith(marker, StringComparison.Ordinal) && trimmed.Length > marker.Length && char.IsWhiteSpace(trimmed[marker.Length]));
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool IsSequenceItem(ReadOnlySpan<char> content) =>
        content.Length > 0 && content[0] == '-' && (content.Length == 1 || content[1] is ' ' or '\t');

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int CountIndent(ReadOnlySpan<char> line)
    {
        var count = 0;
        while (count < line.Length && line[count] == ' ')
        {
            count++;
        }

        return count;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int CountLeadingSpaces(ReadOnlySpan<char> text)
    {
        var count = 0;
        while (count < text.Length && text[count] is ' ' or '\t')
        {
            count++;
        }

        return count;
    }

    private static bool AllSpaces(ReadOnlySpan<char> text)
    {
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] is not ' ' and not '\t') return false;
        }

        return true;
    }

    private static bool LooksLikeNumber(ReadOnlySpan<char> s) =>
        long.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out _) ||
        double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out _);

    private static void MergeInto(List<KeyValuePair<string, StructuredNode>> target, StructuredNode source)
    {
        if (source.Kind == StructuredNodeKind.Object && source.Properties is not null)
        {
            var srcProps = source.Properties;
            for (var i = 0; i < srcProps.Count; i++)
            {
                var kvp = srcProps[i];
                var exists = false;
                for (var j = 0; j < target.Count; j++)
                {
                    if (ReferenceEquals(target[j].Key, kvp.Key) || string.Equals(target[j].Key, kvp.Key, StringComparison.Ordinal))
                    {
                        exists = true;
                        break;
                    }
                }

                if (!exists)
                {
                    target.Add(kvp);
                }
            }
        }
        else if (source.Kind == StructuredNodeKind.Array && source.Items is not null)
        {
            var srcItems = source.Items;
            for (var i = 0; i < srcItems.Count; i++)
            {
                MergeInto(target, srcItems[i]);
            }
        }
    }

    private static void SetOrAdd(List<KeyValuePair<string, StructuredNode>> target, string key, StructuredNode value)
    {
        for (var i = 0; i < target.Count; i++)
        {
            var existingKey = target[i].Key;
            if (ReferenceEquals(existingKey, key) || string.Equals(existingKey, key, StringComparison.Ordinal))
            {
                target[i] = new KeyValuePair<string, StructuredNode>(key, value);
                return;
            }
        }

        target.Add(new KeyValuePair<string, StructuredNode>(key, value));
    }
}
