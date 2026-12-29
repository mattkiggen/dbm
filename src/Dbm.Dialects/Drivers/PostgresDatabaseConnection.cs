using System.Data.Common;
using Dbm.Core.Abstractions;
using Dbm.Core.Sql;
using Dbm.Dialects.Urls;
using Npgsql;

namespace Dbm.Dialects.Drivers;

public sealed class PostgresDatabaseConnection(string connectionString, string dialectName = "postgresql")
    : AdoNetDatabaseConnectionBase(connectionString)
{
    public override string DialectName => dialectName;
    public override string? DatabaseProductName => dialectName == "cockroachdb" ? "CockroachDB" : "PostgreSQL";

    protected override DbConnection CreateDbConnection(string connectionString) =>
        new NpgsqlConnection(connectionString);

    public override async Task<int> ExecuteBatchNonQueryAsync(
        IReadOnlyList<SqlStatement> statements,
        IDatabaseTransaction? transaction = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(statements);
        if (statements.Count <= 1)
        {
            return await base.ExecuteBatchNonQueryAsync(statements, transaction, ct).ConfigureAwait(false);
        }

        // NpgsqlBatch sends each command text verbatim as a single Extended Query Protocol
        // Parse message, so multi-command SQL (e.g. splitStatements=false, stored logic, or
        // custom endDelimiter blocks containing ';') fails with 42601.
        // Fast path: if no unparameterized statement contains multiple commands, use a single NpgsqlBatch.
        var hasMultiCommand = false;
        for (var i = 0; i < statements.Count; i++)
        {
            var stmt = statements[i];
            if (stmt.Parameters is not { Count: > 0 } && MayContainMultipleCommands(stmt.Sql))
            {
                hasMultiCommand = true;
                break;
            }
        }

        if (!hasMultiCommand)
        {
            return await base.ExecuteBatchNonQueryAsync(statements, transaction, ct).ConfigureAwait(false);
        }

        var totalAffected = 0;
        var pending = new List<SqlStatement>(statements.Count);

        for (var i = 0; i < statements.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var stmt = statements[i];

            if (stmt.Parameters is not { Count: > 0 } && MayContainMultipleCommands(stmt.Sql))
            {
                if (pending.Count > 0)
                {
                    totalAffected += await base.ExecuteBatchNonQueryAsync(pending, transaction, ct).ConfigureAwait(false);
                    pending.Clear();
                }

                totalAffected += await ExecuteNonQueryAsync(stmt.Sql, null, transaction, ct).ConfigureAwait(false);
            }
            else
            {
                pending.Add(stmt);
            }
        }

        if (pending.Count > 0)
        {
            totalAffected += await base.ExecuteBatchNonQueryAsync(pending, transaction, ct).ConfigureAwait(false);
        }

        return totalAffected;
    }

    public static bool MayContainMultipleCommands(string sql)
    {
        if (string.IsNullOrEmpty(sql))
        {
            return false;
        }

        var firstSemi = sql.IndexOf(';');
        if (firstSemi < 0)
        {
            return false;
        }

        // A single trailing semicolon (with optional trailing whitespace) is safe inside NpgsqlBatch.
        if (sql.AsSpan(firstSemi + 1).IsWhiteSpace())
        {
            return false;
        }

        // PostgreSQL 14+ BEGIN ATOMIC ... END; is a single server-side statement whose internal
        // semicolons NpgsqlCommand's client-side splitter mistakenly breaks apart.
        if (IsSingleBeginAtomicStatement(sql))
        {
            return false;
        }

        return true;
    }

    private static bool IsSingleBeginAtomicStatement(string sql)
    {
        var span = sql.AsSpan().Trim();
        while (span.Length >= 2)
        {
            if (span.StartsWith("--"))
            {
                var nl = span.IndexOf('\n');
                span = nl < 0 ? ReadOnlySpan<char>.Empty : span[(nl + 1)..].TrimStart();
                continue;
            }

            if (span.StartsWith("/*"))
            {
                var close = span.IndexOf("*/");
                span = close < 0 ? ReadOnlySpan<char>.Empty : span[(close + 2)..].TrimStart();
                continue;
            }

            break;
        }

        if (!span.StartsWith("CREATE ", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (span.IndexOf("BEGIN ATOMIC", StringComparison.OrdinalIgnoreCase) < 0)
        {
            return false;
        }

        if (span.EndsWith(';'))
        {
            span = span[..^1].TrimEnd();
        }

        return span.EndsWith("END", StringComparison.OrdinalIgnoreCase) &&
               (span.Length == 3 || !char.IsAsciiLetterOrDigit(span[^4]) && span[^4] != '_');
    }
}

public sealed class PostgresDatabaseDriver(string dialectName = "postgresql") : IDatabaseDriver
{
    public string DialectName => dialectName;

    public bool CanHandle(string connectionString)
    {
        try
        {
            var parsed = JdbcUrlParser.Parse(connectionString);
            return !parsed.IsOffline && parsed.DialectName == dialectName;
        }
        catch
        {
            return false;
        }
    }

    public IDatabaseConnection CreateConnection(string connectionString)
    {
        var parsed = JdbcUrlParser.Parse(connectionString);
        return new PostgresDatabaseConnection(parsed.ConnectionString, dialectName);
    }
}
