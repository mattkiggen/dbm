using System.Collections.Concurrent;

namespace DotSchema.Core.Expressions;

/// <summary>
/// Evaluates Liquibase <c>dbms</c> filter expressions (<c>all</c>, <c>none</c>, <c>!dbms</c>,
/// comma-separated lists, and dialect aliases such as <c>postgres</c>/<c>postgresql</c>, <c>sqlserver</c>/<c>mssql</c>).
/// Caches parsed expressions for fast repeated evaluation.
/// </summary>
public static class DbmsMatcher
{
    private const int MaxCacheSize = 256;
    private static readonly ConcurrentDictionary<string, CompiledDbmsExpression> Cache = new(StringComparer.Ordinal);

    public static string NormalizeDbmsName(string dbms)
    {
        var span = dbms.AsSpan().Trim();
        if (span.Equals("postgres", StringComparison.OrdinalIgnoreCase) ||
            span.Equals("postgresql", StringComparison.OrdinalIgnoreCase) ||
            span.Equals("pg", StringComparison.OrdinalIgnoreCase) ||
            span.Equals("pgsql", StringComparison.OrdinalIgnoreCase))
        {
            return "postgresql";
        }

        if (span.Equals("mssql", StringComparison.OrdinalIgnoreCase) ||
            span.Equals("sqlserver", StringComparison.OrdinalIgnoreCase) ||
            span.Equals("sql_server", StringComparison.OrdinalIgnoreCase) ||
            span.Equals("tsql", StringComparison.OrdinalIgnoreCase))
        {
            return "mssql";
        }

        if (span.Equals("sqlite", StringComparison.OrdinalIgnoreCase) ||
            span.Equals("sqlite3", StringComparison.OrdinalIgnoreCase))
        {
            return "sqlite";
        }

        if (span.Equals("mysql", StringComparison.OrdinalIgnoreCase) ||
            span.Equals("mysql8", StringComparison.OrdinalIgnoreCase))
        {
            return "mysql";
        }

        if (span.Equals("mariadb", StringComparison.OrdinalIgnoreCase))
        {
            return "mariadb";
        }

        if (span.Equals("oracle", StringComparison.OrdinalIgnoreCase) ||
            span.Equals("orcl", StringComparison.OrdinalIgnoreCase))
        {
            return "oracle";
        }

        if (span.Equals("h2", StringComparison.OrdinalIgnoreCase))
        {
            return "h2";
        }

        return span.ToString().ToLowerInvariant();
    }

    public static bool Matches(string? dbmsExpression, string? targetDbms)
    {
        if (string.IsNullOrWhiteSpace(dbmsExpression) || string.IsNullOrWhiteSpace(targetDbms))
        {
            return true;
        }

        if (!Cache.TryGetValue(dbmsExpression, out var compiled))
        {
            compiled = Compile(dbmsExpression);
            if (Cache.Count < MaxCacheSize)
            {
                Cache.TryAdd(dbmsExpression, compiled);
            }
        }

        if (compiled.AlwaysTrue)
        {
            return true;
        }

        if (compiled.AlwaysFalse)
        {
            return false;
        }

        var normalizedTarget = NormalizeDbmsName(targetDbms);

        if (compiled.Exclusions is not null)
        {
            for (var i = 0; i < compiled.Exclusions.Length; i++)
            {
                if (compiled.Exclusions[i].Equals(normalizedTarget, StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }
            }
        }

        if (!compiled.HasInclusions || compiled.IncludeAll)
        {
            return true;
        }

        if (compiled.Inclusions is not null)
        {
            for (var i = 0; i < compiled.Inclusions.Length; i++)
            {
                if (compiled.Inclusions[i].Equals(normalizedTarget, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static CompiledDbmsExpression Compile(string dbmsExpression)
    {
        var parts = dbmsExpression.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length == 0)
        {
            return CompiledDbmsExpression.True;
        }

        List<string>? inclusions = null;
        List<string>? exclusions = null;
        var hasInclusions = false;
        var includeAll = false;

        foreach (var rawPart in parts)
        {
            var part = rawPart.Trim();
            if (part.Length == 0)
            {
                continue;
            }

            if (part.Equals("none", StringComparison.OrdinalIgnoreCase))
            {
                return CompiledDbmsExpression.False;
            }

            if (part.StartsWith('!'))
            {
                var excluded = NormalizeDbmsName(part[1..]);
                if (excluded.Equals("all", StringComparison.OrdinalIgnoreCase))
                {
                    return CompiledDbmsExpression.False;
                }

                exclusions ??= [];
                exclusions.Add(excluded);
            }
            else
            {
                hasInclusions = true;
                var included = NormalizeDbmsName(part);
                if (included.Equals("all", StringComparison.OrdinalIgnoreCase))
                {
                    includeAll = true;
                }
                else
                {
                    inclusions ??= [];
                    inclusions.Add(included);
                }
            }
        }

        return new CompiledDbmsExpression(
            AlwaysTrue: (!hasInclusions || includeAll) && exclusions is null,
            AlwaysFalse: false,
            HasInclusions: hasInclusions,
            IncludeAll: includeAll,
            Inclusions: inclusions?.ToArray(),
            Exclusions: exclusions?.ToArray());
    }

    private sealed record CompiledDbmsExpression(
        bool AlwaysTrue,
        bool AlwaysFalse,
        bool HasInclusions,
        bool IncludeAll,
        string[]? Inclusions,
        string[]? Exclusions)
    {
        public static readonly CompiledDbmsExpression True = new(true, false, false, false, null, null);
        public static readonly CompiledDbmsExpression False = new(false, true, false, false, null, null);
    }
}
