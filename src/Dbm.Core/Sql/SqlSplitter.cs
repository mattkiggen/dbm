using System.Buffers;
using System.Collections.Concurrent;
using System.Text;
using System.Text.RegularExpressions;

namespace Dbm.Core.Sql;

/// <summary>
/// Delimiter-aware, quote-aware, comment-aware SQL splitter supporting standard SQL,
/// PostgreSQL <c>$$</c>/<c>$tag$</c> dollar-quoting, SQL Server <c>GO</c>, Oracle <c>/</c>,
/// and custom Liquibase <c>endDelimiter</c> patterns.
/// </summary>
public static class SqlSplitter
{
    private const int MaxCacheSize = 256;

    private static readonly SearchValues<char> DefaultLiteralSpecial = SearchValues.Create(";'\"`-/$");
    private static readonly SearchValues<char> StripCommentsSpecial = SearchValues.Create("-/'\"$");
    private static readonly SearchValues<char> LineStateSpecial = SearchValues.Create("-/'\"`$");
    private static readonly SearchValues<char> BlockCommentSpecial = SearchValues.Create("/*");
    private static readonly ConcurrentDictionary<string, Regex> RegexCache = new(StringComparer.Ordinal);
    private static readonly ConcurrentDictionary<char, SearchValues<char>> CustomDelimNoDollarCache = new();
    private static readonly ConcurrentDictionary<char, SearchValues<char>> CustomDelimWithDollarCache = new();

    public static IReadOnlyList<string> Split(
        string sql,
        bool splitStatements = true,
        bool stripComments = false,
        string? endDelimiter = null)
    {
        if (string.IsNullOrWhiteSpace(sql))
        {
            return [];
        }

        var normalized = NormalizeLineEndings(sql);
        var delimiter = string.IsNullOrEmpty(endDelimiter) ? ";" : endDelimiter;

        if (!splitStatements)
        {
            var single = stripComments ? StripCommentsOnly(normalized) : normalized;
            var trimmed = single.Trim();
            return trimmed.Length > 0 ? [trimmed] : [];
        }

        if (delimiter.Length == 1 && delimiter[0] == ';')
        {
            return SplitByLiteralDelimiter(normalized, delimiter, stripComments);
        }

        if (IsLineDelimiter(delimiter, out var lineToken, out var caseInsensitive))
        {
            return SplitByLineDelimiter(normalized, lineToken, caseInsensitive, stripComments);
        }

        if (LooksLikeRegexDelimiter(delimiter))
        {
            return SplitByRegexDelimiter(normalized, delimiter, stripComments);
        }

        return SplitByLiteralDelimiter(normalized, delimiter, stripComments);
    }

    private static string NormalizeLineEndings(string sql)
    {
        if (sql.IndexOf('\r') < 0)
        {
            return sql;
        }

        var replaced = sql.Replace("\r\n", "\n", StringComparison.Ordinal);
        return replaced.IndexOf('\r') < 0 ? replaced : replaced.Replace('\r', '\n');
    }

    private static bool IsLineDelimiter(string delimiter, out string token, out bool caseInsensitive)
    {
        if (delimiter.Equals("GO", StringComparison.OrdinalIgnoreCase))
        {
            token = "GO";
            caseInsensitive = true;
            return true;
        }

        if (delimiter.Equals("/", StringComparison.Ordinal))
        {
            token = "/";
            caseInsensitive = false;
            return true;
        }

        if (delimiter.Equals("^\\s*GO\\s*$", StringComparison.OrdinalIgnoreCase))
        {
            token = "GO";
            caseInsensitive = true;
            return true;
        }

        if (delimiter.Equals("^\\s*/\\s*$", StringComparison.Ordinal) ||
            delimiter.Equals("\\n/\\s*\\n|\\n/\\s*$", StringComparison.Ordinal))
        {
            token = "/";
            caseInsensitive = false;
            return true;
        }

        var unescaped = delimiter.IndexOf("\\n", StringComparison.Ordinal) >= 0
            ? delimiter.Replace("\\n", "\n", StringComparison.Ordinal).Trim()
            : delimiter.Trim();

        if (unescaped.Equals("GO", StringComparison.OrdinalIgnoreCase))
        {
            token = "GO";
            caseInsensitive = true;
            return true;
        }

        if (unescaped.Equals("/", StringComparison.Ordinal))
        {
            token = "/";
            caseInsensitive = false;
            return true;
        }

        token = string.Empty;
        caseInsensitive = false;
        return false;
    }

    private static bool LooksLikeRegexDelimiter(string delimiter)
    {
        return delimiter.Contains("\\n", StringComparison.Ordinal) ||
               delimiter.Contains("\\s", StringComparison.Ordinal) ||
               delimiter.StartsWith('^') ||
               delimiter.EndsWith('$');
    }

    private static IReadOnlyList<string> SplitByLineDelimiter(
        string sql,
        string lineToken,
        bool caseInsensitive,
        bool stripComments)
    {
        var statements = new List<string>();
        var current = new StringBuilder();
        var comparison = caseInsensitive ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        var tokenSpan = lineToken.AsSpan();
        var span = sql.AsSpan();

        var inSingleQuote = false;
        var inDoubleQuote = false;
        var inBacktick = false;
        var blockCommentDepth = 0;
        string? dollarTag = null;

        var pos = 0;
        var len = span.Length;
        while (pos <= len)
        {
            var nextNewline = span[pos..].IndexOf('\n');
            var lineEnd = nextNewline < 0 ? len : pos + nextNewline;
            var line = span.Slice(pos, lineEnd - pos);

            var isTopLevel = !inSingleQuote && !inDoubleQuote && !inBacktick && blockCommentDepth == 0 && dollarTag is null;

            if (isTopLevel && line.Trim().Equals(tokenSpan, comparison))
            {
                FlushStatement(current, statements, stripComments);
            }
            else
            {
                if (current.Length > 0)
                {
                    current.Append('\n');
                }

                current.Append(line);

                // Advance lexical state across the line so delimiters inside quotes/comments/dollar-quotes are ignored.
                ScanLineState(line, ref inSingleQuote, ref inDoubleQuote, ref inBacktick, ref blockCommentDepth, ref dollarTag);
            }

            if (nextNewline < 0)
            {
                break;
            }

            pos = lineEnd + 1;
        }

        FlushStatement(current, statements, stripComments);
        return statements;
    }

    private static IReadOnlyList<string> SplitByRegexDelimiter(string sql, string pattern, bool stripComments)
    {
        var prepared = stripComments ? StripCommentsOnly(sql) : sql;
        var regex = GetOrCreateRegex(pattern);
        var parts = regex.Split(prepared);
        var statements = new List<string>(parts.Length);
        for (var i = 0; i < parts.Length; i++)
        {
            var trimmed = parts[i].Trim();
            if (trimmed.Length > 0)
            {
                statements.Add(trimmed);
            }
        }

        return statements;
    }

    private static Regex GetOrCreateRegex(string pattern)
    {
        if (RegexCache.TryGetValue(pattern, out var cached))
        {
            return cached;
        }

        var regexPattern = pattern.Replace("\\n", "\n", StringComparison.Ordinal);
        var regex = new Regex(regexPattern, RegexOptions.Multiline | RegexOptions.IgnoreCase, TimeSpan.FromSeconds(5));
        if (RegexCache.Count < MaxCacheSize)
        {
            RegexCache.TryAdd(pattern, regex);
        }

        return regex;
    }

    private static SearchValues<char> GetLiteralSearchValues(string delimiter, bool allowDollarQuote)
    {
        var first = delimiter[0];
        if (first == ';' && allowDollarQuote)
        {
            return DefaultLiteralSpecial;
        }

        var cache = allowDollarQuote ? CustomDelimWithDollarCache : CustomDelimNoDollarCache;
        if (cache.TryGetValue(first, out var cached))
        {
            return cached;
        }

        SearchValues<char> created = allowDollarQuote
            ? SearchValues.Create([first, '\'', '"', '`', '-', '/', '$'])
            : SearchValues.Create([first, '\'', '"', '`', '-', '/']);

        if (cache.Count < MaxCacheSize)
        {
            cache.TryAdd(first, created);
        }

        return created;
    }

    private static IReadOnlyList<string> SplitByLiteralDelimiter(string sql, string delimiter, bool stripComments)
    {
        var statements = new List<string>();
        StringBuilder? current = null;

        var span = sql.AsSpan();
        var delimSpan = delimiter.AsSpan();
        var delimFirst = delimSpan[0];
        var delimLen = delimSpan.Length;
        var allowDollarQuote = delimFirst != '$';
        var specialChars = GetLiteralSearchValues(delimiter, allowDollarQuote);

        var i = 0;
        var stmtStart = 0;
        var len = span.Length;

        while (i < len)
        {
            var rel = span[i..].IndexOfAny(specialChars);
            if (rel < 0)
            {
                break;
            }

            i += rel;
            var ch = span[i];

            // Single-line comment --
            if (ch == '-' && i + 1 < len && span[i + 1] == '-')
            {
                var commentStart = i;
                i += 2;
                var nlRel = span[i..].IndexOf('\n');
                i = nlRel < 0 ? len : i + nlRel;

                if (stripComments)
                {
                    if (commentStart > stmtStart)
                    {
                        if (current is not null)
                        {
                            current.Append(span.Slice(stmtStart, commentStart - stmtStart));
                        }
                        else
                        {
                            current = new StringBuilder(Math.Max(64, commentStart - stmtStart));
                            current.Append(span.Slice(stmtStart, commentStart - stmtStart));
                        }
                    }

                    stmtStart = i;
                }

                if (i < len)
                {
                    i++; // advance past '\n'
                }

                continue;
            }

            // Block comment /* ... */ (supports nesting)
            if (ch == '/' && i + 1 < len && span[i + 1] == '*')
            {
                var commentStart = i;
                i = SkipBlockComment(span, i);

                if (stripComments)
                {
                    if (current is null)
                    {
                        current = new StringBuilder(Math.Max(64, commentStart - stmtStart + 16));
                    }

                    if (commentStart > stmtStart)
                    {
                        current.Append(span.Slice(stmtStart, commentStart - stmtStart));
                    }

                    current.Append(' ');
                    stmtStart = i;
                }

                continue;
            }

            // Quoted strings/identifiers: '...', "...", `...`
            if (ch is '\'' or '"' or '`')
            {
                i = SkipQuoted(span, i, ch);
                continue;
            }

            // PostgreSQL dollar-quoting $$...$$ or $tag$...$tag$
            if (allowDollarQuote && ch == '$' && TryReadDollarTag(span, i, out var tag))
            {
                i += tag.Length;
                var closeRel = span[i..].IndexOf(tag, StringComparison.Ordinal);
                i = closeRel >= 0 ? i + closeRel + tag.Length : len;
                continue;
            }

            // Check delimiter match
            if (ch == delimFirst && i + delimLen <= len && span.Slice(i, delimLen).Equals(delimSpan, StringComparison.Ordinal))
            {
                if (current is null)
                {
                    var slice = span.Slice(stmtStart, i - stmtStart).Trim();
                    if (!slice.IsEmpty)
                    {
                        statements.Add(slice.ToString());
                    }
                }
                else
                {
                    if (i > stmtStart)
                    {
                        current.Append(span.Slice(stmtStart, i - stmtStart));
                    }

                    var stmt = current.ToString().Trim();
                    if (stmt.Length > 0)
                    {
                        statements.Add(stmt);
                    }

                    current.Clear();
                }

                i += delimLen;
                stmtStart = i;
                continue;
            }

            i++;
        }

        if (current is null)
        {
            var tail = span[stmtStart..].Trim();
            if (!tail.IsEmpty)
            {
                statements.Add(tail.ToString());
            }
        }
        else
        {
            if (len > stmtStart)
            {
                current.Append(span[stmtStart..]);
            }

            var tail = current.ToString().Trim();
            if (tail.Length > 0)
            {
                statements.Add(tail);
            }
        }

        return statements;
    }

    private static string StripCommentsOnly(string sql)
    {
        var span = sql.AsSpan();
        StringBuilder? sb = null;
        var i = 0;
        var chunkStart = 0;
        var len = span.Length;

        while (i < len)
        {
            var rel = span[i..].IndexOfAny(StripCommentsSpecial);
            if (rel < 0)
            {
                break;
            }

            i += rel;
            var ch = span[i];

            if (ch == '-' && i + 1 < len && span[i + 1] == '-')
            {
                var commentStart = i;
                i += 2;
                var nlRel = span[i..].IndexOf('\n');
                i = nlRel < 0 ? len : i + nlRel;

                sb ??= new StringBuilder(len);
                if (commentStart > chunkStart)
                {
                    sb.Append(span.Slice(chunkStart, commentStart - chunkStart));
                }

                chunkStart = i;
                if (i < len)
                {
                    i++; // keep '\n'
                }

                continue;
            }

            if (ch == '/' && i + 1 < len && span[i + 1] == '*')
            {
                var commentStart = i;
                i = SkipBlockComment(span, i);

                sb ??= new StringBuilder(len);
                if (commentStart > chunkStart)
                {
                    sb.Append(span.Slice(chunkStart, commentStart - chunkStart));
                }

                sb.Append(' ');
                chunkStart = i;
                continue;
            }

            if (ch is '\'' or '"')
            {
                i = SkipQuoted(span, i, ch);
                continue;
            }

            if (ch == '$' && TryReadDollarTag(span, i, out var tag))
            {
                i += tag.Length;
                var closeRel = span[i..].IndexOf(tag, StringComparison.Ordinal);
                i = closeRel >= 0 ? i + closeRel + tag.Length : len;
                continue;
            }

            i++;
        }

        if (sb is null)
        {
            return sql;
        }

        if (len > chunkStart)
        {
            sb.Append(span[chunkStart..]);
        }

        return sb.ToString();
    }

    private static readonly SearchValues<char> SingleQuoteEscapeSpecial = SearchValues.Create("'\\");

    private static int SkipQuoted(ReadOnlySpan<char> span, int start, char quoteChar)
    {
        var i = start + 1;
        var len = span.Length;
        var isPostgresEscapeString =
            quoteChar == '\'' &&
            start > 0 &&
            (span[start - 1] is 'E' or 'e') &&
            (start == 1 || !IsIdentifierChar(span[start - 2]));

        if (isPostgresEscapeString)
        {
            while (i < len)
            {
                var nextRel = span[i..].IndexOfAny(SingleQuoteEscapeSpecial);
                if (nextRel < 0)
                {
                    return len;
                }

                i += nextRel;
                if (span[i] == '\\')
                {
                    i += i + 1 < len ? 2 : 1;
                    continue;
                }

                if (i + 1 < len && span[i + 1] == '\'')
                {
                    i += 2;
                    continue;
                }

                return i + 1;
            }

            return len;
        }

        while (i < len)
        {
            var nextRel = span[i..].IndexOf(quoteChar);
            if (nextRel < 0)
            {
                return len;
            }

            i += nextRel;
            if (i + 1 < len && span[i + 1] == quoteChar)
            {
                i += 2;
                continue;
            }

            return i + 1;
        }

        return len;
    }

    private static bool IsIdentifierChar(char c) =>
        char.IsAsciiLetterOrDigit(c) || c is '_' or '$';

    private static int SkipBlockComment(ReadOnlySpan<char> span, int start)
    {
        var depth = 1;
        var i = start + 2;
        var len = span.Length;
        while (i < len && depth > 0)
        {
            var rel = span[i..].IndexOfAny(BlockCommentSpecial);
            if (rel < 0)
            {
                return len;
            }

            i += rel;
            if (span[i] == '/' && i + 1 < len && span[i + 1] == '*')
            {
                depth++;
                i += 2;
            }
            else if (span[i] == '*' && i + 1 < len && span[i + 1] == '/')
            {
                depth--;
                i += 2;
            }
            else
            {
                i++;
            }
        }

        return i;
    }

    private static void ScanLineState(
        ReadOnlySpan<char> line,
        ref bool inSingleQuote,
        ref bool inDoubleQuote,
        ref bool inBacktick,
        ref int blockCommentDepth,
        ref string? dollarTag)
    {
        var i = 0;
        var len = line.Length;
        while (i < len)
        {
            if (blockCommentDepth > 0)
            {
                var rel = line[i..].IndexOfAny(BlockCommentSpecial);
                if (rel < 0)
                {
                    return;
                }

                i += rel;
                if (line[i] == '/' && i + 1 < len && line[i + 1] == '*')
                {
                    blockCommentDepth++;
                    i += 2;
                }
                else if (line[i] == '*' && i + 1 < len && line[i + 1] == '/')
                {
                    blockCommentDepth--;
                    i += 2;
                }
                else
                {
                    i++;
                }

                continue;
            }

            if (dollarTag is not null)
            {
                var closeRel = line[i..].IndexOf(dollarTag.AsSpan(), StringComparison.Ordinal);
                if (closeRel < 0)
                {
                    return;
                }

                i += closeRel + dollarTag.Length;
                dollarTag = null;
                continue;
            }

            if (inSingleQuote)
            {
                var nextRel = line[i..].IndexOf('\'');
                if (nextRel < 0)
                {
                    return;
                }

                i += nextRel;
                if (i + 1 < len && line[i + 1] == '\'')
                {
                    i += 2;
                    continue;
                }

                inSingleQuote = false;
                i++;
                continue;
            }

            if (inDoubleQuote)
            {
                var nextRel = line[i..].IndexOf('"');
                if (nextRel < 0)
                {
                    return;
                }

                i += nextRel;
                if (i + 1 < len && line[i + 1] == '"')
                {
                    i += 2;
                    continue;
                }

                inDoubleQuote = false;
                i++;
                continue;
            }

            if (inBacktick)
            {
                var nextRel = line[i..].IndexOf('`');
                if (nextRel < 0)
                {
                    return;
                }

                i += nextRel;
                if (i + 1 < len && line[i + 1] == '`')
                {
                    i += 2;
                    continue;
                }

                inBacktick = false;
                i++;
                continue;
            }

            var specialRel = line[i..].IndexOfAny(LineStateSpecial);
            if (specialRel < 0)
            {
                return;
            }

            i += specialRel;
            var ch = line[i];

            if (ch == '-' && i + 1 < len && line[i + 1] == '-')
            {
                return; // rest of line is comment
            }

            if (ch == '/' && i + 1 < len && line[i + 1] == '*')
            {
                blockCommentDepth = 1;
                i += 2;
                continue;
            }

            if (ch == '\'')
            {
                inSingleQuote = true;
                i++;
                continue;
            }

            if (ch == '"')
            {
                inDoubleQuote = true;
                i++;
                continue;
            }

            if (ch == '`')
            {
                inBacktick = true;
                i++;
                continue;
            }

            if (ch == '$' && TryReadDollarTag(line, i, out var tag))
            {
                dollarTag = tag.ToString();
                i += tag.Length;
                continue;
            }

            i++;
        }
    }

    private static bool TryReadDollarTag(ReadOnlySpan<char> text, int startIndex, out ReadOnlySpan<char> tag)
    {
        tag = default;
        if (startIndex >= text.Length || text[startIndex] != '$')
        {
            return false;
        }

        if (startIndex + 1 < text.Length && text[startIndex + 1] == '$')
        {
            tag = text.Slice(startIndex, 2);
            return true;
        }

        var i = startIndex + 1;
        if (i >= text.Length || !(char.IsLetter(text[i]) || text[i] == '_'))
        {
            return false;
        }

        i++;
        while (i < text.Length && (char.IsLetterOrDigit(text[i]) || text[i] == '_'))
        {
            i++;
        }

        if (i < text.Length && text[i] == '$')
        {
            tag = text.Slice(startIndex, i + 1 - startIndex);
            return true;
        }

        return false;
    }

    private static void FlushStatement(StringBuilder current, List<string> statements, bool stripComments)
    {
        if (current.Length == 0)
        {
            return;
        }

        var raw = current.ToString();
        current.Clear();
        var processed = stripComments ? StripCommentsOnly(raw) : raw;
        var trimmed = processed.Trim();
        if (trimmed.Length > 0)
        {
            statements.Add(trimmed);
        }
    }
}
