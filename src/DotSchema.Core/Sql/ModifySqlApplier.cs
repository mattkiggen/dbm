using System.Collections.Concurrent;
using System.Text.RegularExpressions;
using DotSchema.Core.Expressions;
using DotSchema.Core.Model;

namespace DotSchema.Core.Sql;

/// <summary>
/// Applies Liquibase <c>modifySql</c> transformation rules (<c>prepend</c>, <c>append</c>,
/// <c>replace</c>, <c>regExpReplace</c>) filtered by DBMS, contexts, labels, and rollback mode.
/// </summary>
public static class ModifySqlApplier
{
    private const int MaxRegexCacheSize = 256;
    private static readonly ConcurrentDictionary<string, Regex> RegexCache = new(StringComparer.Ordinal);

    public static string Apply(
        string sql,
        IReadOnlyList<ModifySqlRule>? rules,
        string? targetDbms = null,
        IEnumerable<string>? runtimeContexts = null,
        string? runtimeLabelFilter = null,
        bool isRollback = false)
    {
        if (string.IsNullOrEmpty(sql) || rules is null || rules.Count == 0)
        {
            return sql;
        }

        var result = sql;
        for (var i = 0; i < rules.Count; i++)
        {
            var rule = rules[i];
            if (isRollback && !rule.ApplyToRollback)
            {
                continue;
            }

            if (!DbmsMatcher.Matches(rule.Dbms, targetDbms))
            {
                continue;
            }

            if (!ContextExpressionEvaluator.Matches(rule.Context, runtimeContexts))
            {
                continue;
            }

            if (!LabelExpressionEvaluator.Matches(rule.Labels, runtimeLabelFilter))
            {
                continue;
            }

            result = rule.Mode switch
            {
                ModifySqlMode.Prepend => (rule.Value ?? string.Empty) + result,
                ModifySqlMode.Append => result + (rule.Value ?? string.Empty),
                ModifySqlMode.Replace when !string.IsNullOrEmpty(rule.Replace) =>
                    result.Replace(rule.Replace, rule.With ?? string.Empty, StringComparison.Ordinal),
                ModifySqlMode.RegExpReplace when !string.IsNullOrEmpty(rule.Replace) =>
                    GetOrCreateRegex(rule.Replace).Replace(result, rule.With ?? string.Empty),
                _ => result
            };
        }

        return result;
    }

    public static IReadOnlyList<SqlStatement> Apply(
        IReadOnlyList<SqlStatement> statements,
        IReadOnlyList<ModifySqlRule>? rules,
        string? targetDbms = null,
        IEnumerable<string>? runtimeContexts = null,
        string? runtimeLabelFilter = null,
        bool isRollback = false)
    {
        if (statements.Count == 0 || rules is null || rules.Count == 0)
        {
            return statements;
        }

        var result = new List<SqlStatement>(statements.Count);
        for (var i = 0; i < statements.Count; i++)
        {
            var stmt = statements[i];
            var modified = Apply(stmt.Sql, rules, targetDbms, runtimeContexts, runtimeLabelFilter, isRollback);
            result.Add(ReferenceEquals(modified, stmt.Sql) ? stmt : stmt with { Sql = modified });
        }

        return result;
    }

    private static Regex GetOrCreateRegex(string pattern)
    {
        if (RegexCache.TryGetValue(pattern, out var cached))
        {
            return cached;
        }

        var regex = new Regex(pattern, RegexOptions.None, TimeSpan.FromSeconds(5));
        if (RegexCache.Count < MaxRegexCacheSize)
        {
            RegexCache.TryAdd(pattern, regex);
        }

        return regex;
    }
}
