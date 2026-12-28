namespace DotSchema.Core.Expressions;

/// <summary>
/// Evaluates Liquibase <c>dbms</c> filter expressions (<c>all</c>, <c>none</c>, <c>!dbms</c>,
/// comma-separated lists, and dialect aliases such as <c>postgres</c>/<c>postgresql</c>, <c>sqlserver</c>/<c>mssql</c>).
/// </summary>
public static class DbmsMatcher
{
    public static string NormalizeDbmsName(string dbms)
    {
        var trimmed = dbms.Trim().ToLowerInvariant();
        return trimmed switch
        {
            "postgres" or "postgresql" or "pg" or "pgsql" => "postgresql",
            "mssql" or "sqlserver" or "sql_server" or "tsql" => "mssql",
            "sqlite" or "sqlite3" => "sqlite",
            "mysql" or "mysql8" => "mysql",
            "mariadb" => "mariadb",
            "oracle" or "orcl" => "oracle",
            "h2" => "h2",
            _ => trimmed
        };
    }

    public static bool Matches(string? dbmsExpression, string? targetDbms)
    {
        if (string.IsNullOrWhiteSpace(dbmsExpression))
        {
            return true;
        }

        if (string.IsNullOrWhiteSpace(targetDbms))
        {
            return true;
        }

        var normalizedTarget = NormalizeDbmsName(targetDbms);
        var parts = dbmsExpression.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length == 0)
        {
            return true;
        }

        var hasInclusions = false;
        var matchedInclusion = false;

        foreach (var rawPart in parts)
        {
            var part = rawPart.Trim();
            if (part.Length == 0)
            {
                continue;
            }

            if (part.Equals("none", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            if (part.StartsWith('!'))
            {
                var excluded = NormalizeDbmsName(part[1..]);
                if (excluded.Equals("all", StringComparison.OrdinalIgnoreCase) ||
                    excluded.Equals(normalizedTarget, StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }
            }
            else
            {
                hasInclusions = true;
                var included = NormalizeDbmsName(part);
                if (included.Equals("all", StringComparison.OrdinalIgnoreCase) ||
                    included.Equals(normalizedTarget, StringComparison.OrdinalIgnoreCase))
                {
                    matchedInclusion = true;
                }
            }
        }

        return !hasInclusions || matchedInclusion;
    }
}
