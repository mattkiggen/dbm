using System.Text;
using System.Text.RegularExpressions;

namespace DotSchema.Core.Sql;

/// <summary>
/// Delimiter-aware, quote-aware, comment-aware SQL splitter supporting standard SQL,
/// PostgreSQL <c>$$</c>/<c>$tag$</c> dollar-quoting, SQL Server <c>GO</c>, Oracle <c>/</c>,
/// and custom Liquibase <c>endDelimiter</c> patterns.
/// </summary>
public static class SqlSplitter
{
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

        var normalized = sql.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        var delimiter = string.IsNullOrEmpty(endDelimiter) ? ";" : endDelimiter;

        if (!splitStatements)
        {
            var single = stripComments ? StripCommentsOnly(normalized) : normalized;
            var trimmed = single.Trim();
            return trimmed.Length > 0 ? [trimmed] : [];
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

    private static bool IsLineDelimiter(string delimiter, out string token, out bool caseInsensitive)
    {
        var unescaped = delimiter.Replace("\\n", "\n", StringComparison.Ordinal).Trim();
        if (unescaped.Equals("GO", StringComparison.OrdinalIgnoreCase) ||
            delimiter.Equals("^\\s*GO\\s*$", StringComparison.OrdinalIgnoreCase))
        {
            token = "GO";
            caseInsensitive = true;
            return true;
        }

        if (unescaped.Equals("/", StringComparison.Ordinal) ||
            delimiter.Equals("^\\s*/\\s*$", StringComparison.Ordinal) ||
            delimiter.Equals("\\n/\\s*\\n|\\n/\\s*$", StringComparison.Ordinal))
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

        var inSingleQuote = false;
        var inDoubleQuote = false;
        var inBacktick = false;
        var blockCommentDepth = 0;
        string? dollarTag = null;

        var lines = sql.Split('\n');
        for (var lineIdx = 0; lineIdx < lines.Length; lineIdx++)
        {
            var line = lines[lineIdx];
            var isTopLevel = !inSingleQuote && !inDoubleQuote && !inBacktick && blockCommentDepth == 0 && dollarTag is null;

            if (isTopLevel && line.Trim().Equals(lineToken, comparison))
            {
                FlushStatement(current, statements, stripComments);
                continue;
            }

            if (current.Length > 0)
            {
                current.Append('\n');
            }

            current.Append(line);

            // Advance lexical state across the line so delimiters inside quotes/comments/dollar-quotes are ignored.
            ScanLineState(line, ref inSingleQuote, ref inDoubleQuote, ref inBacktick, ref blockCommentDepth, ref dollarTag);
        }

        FlushStatement(current, statements, stripComments);
        return statements;
    }

    private static IReadOnlyList<string> SplitByRegexDelimiter(string sql, string pattern, bool stripComments)
    {
        var prepared = stripComments ? StripCommentsOnly(sql) : sql;
        var regexPattern = pattern.Replace("\\n", "\n", StringComparison.Ordinal);
        var regex = new Regex(regexPattern, RegexOptions.Multiline | RegexOptions.IgnoreCase, TimeSpan.FromSeconds(5));
        var parts = regex.Split(prepared);
        var statements = new List<string>(parts.Length);
        foreach (var part in parts)
        {
            var trimmed = part.Trim();
            if (trimmed.Length > 0)
            {
                statements.Add(trimmed);
            }
        }

        return statements;
    }

    private static IReadOnlyList<string> SplitByLiteralDelimiter(string sql, string delimiter, bool stripComments)
    {
        var statements = new List<string>();
        var current = new StringBuilder();

        var i = 0;
        var len = sql.Length;
        var delimLen = delimiter.Length;

        while (i < len)
        {
            var ch = sql[i];

            // Single-line comment --
            if (ch == '-' && i + 1 < len && sql[i + 1] == '-')
            {
                var start = i;
                i += 2;
                while (i < len && sql[i] != '\n')
                {
                    i++;
                }

                if (!stripComments)
                {
                    current.Append(sql, start, i - start);
                }

                if (i < len && sql[i] == '\n')
                {
                    current.Append('\n');
                    i++;
                }

                continue;
            }

            // Block comment /* ... */ (supports nesting)
            if (ch == '/' && i + 1 < len && sql[i + 1] == '*')
            {
                var start = i;
                var depth = 1;
                i += 2;
                while (i < len && depth > 0)
                {
                    if (sql[i] == '/' && i + 1 < len && sql[i + 1] == '*')
                    {
                        depth++;
                        i += 2;
                    }
                    else if (sql[i] == '*' && i + 1 < len && sql[i + 1] == '/')
                    {
                        depth--;
                        i += 2;
                    }
                    else
                    {
                        i++;
                    }
                }

                if (!stripComments)
                {
                    current.Append(sql, start, i - start);
                }
                else
                {
                    current.Append(' ');
                }

                continue;
            }

            // Single-quoted string
            if (ch == '\'')
            {
                var start = i;
                i++;
                while (i < len)
                {
                    if (sql[i] == '\'')
                    {
                        if (i + 1 < len && sql[i + 1] == '\'')
                        {
                            i += 2;
                            continue;
                        }

                        i++;
                        break;
                    }

                    i++;
                }

                current.Append(sql, start, i - start);
                continue;
            }

            // Double-quoted identifier
            if (ch == '"')
            {
                var start = i;
                i++;
                while (i < len)
                {
                    if (sql[i] == '"')
                    {
                        if (i + 1 < len && sql[i + 1] == '"')
                        {
                            i += 2;
                            continue;
                        }

                        i++;
                        break;
                    }

                    i++;
                }

                current.Append(sql, start, i - start);
                continue;
            }

            // Backtick-quoted identifier
            if (ch == '`')
            {
                var start = i;
                i++;
                while (i < len)
                {
                    if (sql[i] == '`')
                    {
                        if (i + 1 < len && sql[i + 1] == '`')
                        {
                            i += 2;
                            continue;
                        }

                        i++;
                        break;
                    }

                    i++;
                }

                current.Append(sql, start, i - start);
                continue;
            }

            // PostgreSQL dollar-quoting $$...$$ or $tag$...$tag$
            if (ch == '$' && !delimiter.StartsWith('$') && TryReadDollarTag(sql, i, out var tag))
            {
                var start = i;
                i += tag.Length;
                var closeIdx = sql.IndexOf(tag, i, StringComparison.Ordinal);
                if (closeIdx >= 0)
                {
                    i = closeIdx + tag.Length;
                }
                else
                {
                    i = len;
                }

                current.Append(sql, start, i - start);
                continue;
            }

            // Check delimiter match
            if (i + delimLen <= len && sql.AsSpan(i, delimLen).Equals(delimiter.AsSpan(), StringComparison.Ordinal))
            {
                var stmt = current.ToString().Trim();
                if (stmt.Length > 0)
                {
                    statements.Add(stmt);
                }

                current.Clear();
                i += delimLen;
                continue;
            }

            current.Append(ch);
            i++;
        }

        var tail = current.ToString().Trim();
        if (tail.Length > 0)
        {
            statements.Add(tail);
        }

        return statements;
    }

    private static string StripCommentsOnly(string sql)
    {
        var sb = new StringBuilder(sql.Length);
        var i = 0;
        var len = sql.Length;

        while (i < len)
        {
            var ch = sql[i];

            if (ch == '-' && i + 1 < len && sql[i + 1] == '-')
            {
                i += 2;
                while (i < len && sql[i] != '\n')
                {
                    i++;
                }

                if (i < len && sql[i] == '\n')
                {
                    sb.Append('\n');
                    i++;
                }

                continue;
            }

            if (ch == '/' && i + 1 < len && sql[i + 1] == '*')
            {
                var depth = 1;
                i += 2;
                while (i < len && depth > 0)
                {
                    if (sql[i] == '/' && i + 1 < len && sql[i + 1] == '*')
                    {
                        depth++;
                        i += 2;
                    }
                    else if (sql[i] == '*' && i + 1 < len && sql[i + 1] == '/')
                    {
                        depth--;
                        i += 2;
                    }
                    else
                    {
                        i++;
                    }
                }

                sb.Append(' ');
                continue;
            }

            if (ch == '\'')
            {
                var start = i;
                i++;
                while (i < len)
                {
                    if (sql[i] == '\'')
                    {
                        if (i + 1 < len && sql[i + 1] == '\'')
                        {
                            i += 2;
                            continue;
                        }

                        i++;
                        break;
                    }

                    i++;
                }

                sb.Append(sql, start, i - start);
                continue;
            }

            if (ch == '"')
            {
                var start = i;
                i++;
                while (i < len)
                {
                    if (sql[i] == '"')
                    {
                        if (i + 1 < len && sql[i + 1] == '"')
                        {
                            i += 2;
                            continue;
                        }

                        i++;
                        break;
                    }

                    i++;
                }

                sb.Append(sql, start, i - start);
                continue;
            }

            if (ch == '$' && TryReadDollarTag(sql, i, out var tag))
            {
                var start = i;
                i += tag.Length;
                var closeIdx = sql.IndexOf(tag, i, StringComparison.Ordinal);
                i = closeIdx >= 0 ? closeIdx + tag.Length : len;
                sb.Append(sql, start, i - start);
                continue;
            }

            sb.Append(ch);
            i++;
        }

        return sb.ToString();
    }

    private static void ScanLineState(
        string line,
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
                if (i + dollarTag.Length <= len &&
                    line.AsSpan(i, dollarTag.Length).Equals(dollarTag.AsSpan(), StringComparison.Ordinal))
                {
                    i += dollarTag.Length;
                    dollarTag = null;
                }
                else
                {
                    i++;
                }

                continue;
            }

            if (inSingleQuote)
            {
                if (line[i] == '\'')
                {
                    if (i + 1 < len && line[i + 1] == '\'')
                    {
                        i += 2;
                        continue;
                    }

                    inSingleQuote = false;
                }

                i++;
                continue;
            }

            if (inDoubleQuote)
            {
                if (line[i] == '"')
                {
                    if (i + 1 < len && line[i + 1] == '"')
                    {
                        i += 2;
                        continue;
                    }

                    inDoubleQuote = false;
                }

                i++;
                continue;
            }

            if (inBacktick)
            {
                if (line[i] == '`')
                {
                    if (i + 1 < len && line[i + 1] == '`')
                    {
                        i += 2;
                        continue;
                    }

                    inBacktick = false;
                }

                i++;
                continue;
            }

            if (line[i] == '-' && i + 1 < len && line[i + 1] == '-')
            {
                break; // rest of line is comment
            }

            if (line[i] == '/' && i + 1 < len && line[i + 1] == '*')
            {
                blockCommentDepth = 1;
                i += 2;
                continue;
            }

            if (line[i] == '\'')
            {
                inSingleQuote = true;
                i++;
                continue;
            }

            if (line[i] == '"')
            {
                inDoubleQuote = true;
                i++;
                continue;
            }

            if (line[i] == '`')
            {
                inBacktick = true;
                i++;
                continue;
            }

            if (line[i] == '$' && TryReadDollarTag(line, i, out var tag))
            {
                dollarTag = tag;
                i += tag.Length;
                continue;
            }

            i++;
        }
    }

    private static bool TryReadDollarTag(string text, int startIndex, out string tag)
    {
        tag = string.Empty;
        if (startIndex >= text.Length || text[startIndex] != '$')
        {
            return false;
        }

        if (startIndex + 1 < text.Length && text[startIndex + 1] == '$')
        {
            tag = "$$";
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
            tag = text[startIndex..(i + 1)];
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
