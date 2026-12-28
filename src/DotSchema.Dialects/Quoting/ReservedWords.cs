using System.Collections.Frozen;

namespace DotSchema.Dialects.Quoting;

/// <summary>
/// Dialect-aware SQL reserved keyword sets used by <see cref="DotSchema.Core.Model.ObjectQuotingStrategy.QuoteOnlyReservedWords"/>.
/// </summary>
internal static class ReservedWords
{
    private static readonly FrozenSet<string> Standard = new[]
    {
        "ADD", "ALL", "ALTER", "AND", "ANY", "AS", "ASC", "AUTHORIZATION", "BACKUP", "BEGIN",
        "BETWEEN", "BY", "CASCADE", "CASE", "CAST", "CHECK", "CLOSE", "CLUSTERED", "COALESCE",
        "COLLATE", "COLUMN", "COMMIT", "CONSTRAINT", "CREATE", "CROSS", "CURRENT", "CURRENT_DATE",
        "CURRENT_TIME", "CURRENT_TIMESTAMP", "CURRENT_USER", "CURSOR", "DATABASE", "DEFAULT",
        "DELETE", "DESC", "DISTINCT", "DROP", "ELSE", "END", "ESCAPE", "EXCEPT", "EXEC", "EXECUTE",
        "EXISTS", "FETCH", "FOR", "FOREIGN", "FROM", "FULL", "FUNCTION", "GRANT", "GROUP", "HAVING",
        "IDENTITY", "IF", "IN", "INDEX", "INNER", "INSERT", "INTERSECT", "INTO", "IS", "JOIN", "KEY",
        "LEFT", "LIKE", "LIMIT", "NATURAL", "NOT", "NULL", "OFFSET", "ON", "OPEN", "OPTION", "OR",
        "ORDER", "OUTER", "OVER", "PRIMARY", "PROCEDURE", "PUBLIC", "REFERENCES", "REVOKE", "RIGHT",
        "ROLLBACK", "ROW", "ROWS", "SCHEMA", "SELECT", "SEQUENCE", "SESSION_USER", "SET", "SOME",
        "START", "SYSDATE", "TABLE", "TEMPORARY", "THEN", "TO", "TRANSACTION", "TRIGGER", "TRUNCATE",
        "UNION", "UNIQUE", "UPDATE", "USER", "USING", "VALUE", "VALUES", "VIEW", "WHEN", "WHERE",
        "WITH", "YEAR", "MONTH", "DAY", "HOUR", "MINUTE", "SECOND", "TIMESTAMP", "DATE", "TIME",
        "LEVEL", "MODE", "NUMBER", "OPTION", "POSITION", "RANGE", "ROLE", "ROWNUM", "SIZE", "STATUS",
        "TYPE", "UID", "USAGE", "VALIDATE", "VARCHAR", "WINDOW", "ZONE", "LANGUAGE", "LOCAL", "NAME",
        "NEXT", "NO", "OF", "OLD", "NEW", "ONLY", "OUT", "OUTPUT", "OWNER", "PARAMETER", "PARTITION",
        "PERCENT", "PLAN", "PRECISION", "PRIOR", "PRIVILEGES", "READ", "RECURSIVE", "RELATIVE",
        "RELEASE", "RENAME", "REPLACE", "RESTRICT", "RETURN", "RETURNS", "REUSE", "RULE", "SAVEPOINT",
        "SCROLL", "SEARCH", "SECTION", "SESSION", "SIGNAL", "SIMILAR", "SNAPSHOT", "SOME", "SPACE",
        "SQL", "STATE", "STATEMENT", "STATIC", "STORAGE", "SYMMETRIC", "SYSTEM", "SYSTEM_USER",
        "TABLESPACE", "TEMP", "THEN", "TRAILING", "TRANSLATE", "TRUE", "FALSE", "UNKNOWN", "USAGE",
        "VARYING", "WHENEVER", "WORK", "WRITE", "ABORT", "ACTION", "ANALYZE", "ATTACH", "AUTOINCREMENT",
        "COMMENT", "CONFLICT", "DATA", "DESC", "DO", "EACH", "EXCLUSIVE", "EXPLAIN", "FAIL", "FILTER",
        "FIRST", "FOLLOWING", "GENERATED", "GLOB", "GROUPS", "IGNORE", "IMMEDIATE", "INDEXED",
        "INSTEAD", "LAST", "MATCH", "MATERIALIZED", "NOTHING", "NULLS", "OTHERS", "PRAGMA", "PRECEDING",
        "QUERY", "RAISE", "REINDEX", "SHOW", "TEXT", "TIES", "UNBOUNDED", "VACUUM", "VIRTUAL",
        "WITHOUT", "PASSWORD", "GROUPS", "RANK", "DENSE_RANK", "CHANGE", "KEYS", "LINES", "LOCK",
        "LONG", "MEDIUMBLOB", "MEDIUMINT", "MEDIUMTEXT", "MOD", "OPTIMIZE", "PURGE", "REGEXP",
        "REQUIRE", "RLIKE", "SCHEMAS", "SEPARATOR", "SPATIAL", "SSL", "STRAIGHT_JOIN", "TERMINATED",
        "TINYBLOB", "TINYINT", "TINYTEXT", "UNSIGNED", "UNLOCK", "USE", "UTC_DATE", "UTC_TIME",
        "UTC_TIMESTAMP", "ZEROFILL", "TOP", "GO", "MERGE", "PERCENT", "PIVOT", "PRINT", "PROC",
        "RAISERROR", "READTEXT", "RECONFIGURE", "REPLICATION", "RESTORE", "ROWCOUNT", "ROWGUIDCOL",
        "SHUTDOWN", "STATISTICS", "TEXTSIZE", "TRAN", "TSEQUAL", "UNPIVOT", "UPDATETEXT", "WAITFOR",
        "WRITETEXT", "ACCESS", "AUDIT", "CLUSTER", "COMPRESS", "CONNECT", "EXCLUSIVE", "FILE",
        "IDENTIFIED", "INCREMENT", "INITIAL", "MAXEXTENTS", "MINUS", "MLSLABEL", "NOCOMPRESS",
        "NOWAIT", "OFFLINE", "ONLINE", "PCTFREE", "RAW", "RESOURCE", "ROWID", "SHARE", "START",
        "SUCCESSFUL", "SYNONYM", "SYSTIMESTAMP", "VARCHAR2", "NVARCHAR2", "CLOB", "NCLOB", "BLOB"
    }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    public static bool IsReservedWord(string identifier) => Standard.Contains(identifier);

    public static bool IsSimpleIdentifier(string identifier)
    {
        if (string.IsNullOrEmpty(identifier))
        {
            return false;
        }

        var first = identifier[0];
        if (!(char.IsAsciiLetter(first) || first == '_'))
        {
            return false;
        }

        for (var i = 1; i < identifier.Length; i++)
        {
            var c = identifier[i];
            if (!(char.IsAsciiLetterOrDigit(c) || c == '_'))
            {
                return false;
            }
        }

        return true;
    }
}
