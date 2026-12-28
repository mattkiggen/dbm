using System.Data.Common;
using DotSchema.Core.Abstractions;
using DotSchema.Core.Exceptions;
using DotSchema.Core.Sql;
using DotSchema.Dialects.Urls;
using Microsoft.Data.Sqlite;

namespace DotSchema.Dialects.Drivers;

public sealed class SqliteDatabaseConnection(string connectionString)
    : AdoNetDatabaseConnectionBase(connectionString)
{
    private const string MemoryPragmas =
        "PRAGMA foreign_keys = ON; PRAGMA temp_store = MEMORY; PRAGMA cache_size = -64000; PRAGMA busy_timeout = 5000;";

    private const string FilePragmas =
        "PRAGMA foreign_keys = ON; PRAGMA temp_store = MEMORY; PRAGMA cache_size = -64000; PRAGMA busy_timeout = 5000; PRAGMA journal_mode = WAL; PRAGMA synchronous = NORMAL;";

    public override string DialectName => "sqlite";
    public override string? DatabaseProductName => "SQLite";

    protected override DbConnection CreateDbConnection(string connectionString) =>
        new SqliteConnection(connectionString);

    protected override void OnOpened(DbConnection connection)
    {
        var csb = new SqliteConnectionStringBuilder(ConnectionString);
        var isInMemory = csb.Mode == SqliteOpenMode.Memory ||
                         csb.DataSource.Equals(":memory:", StringComparison.OrdinalIgnoreCase);

        using var cmd = connection.CreateCommand();
        cmd.CommandText = isInMemory ? MemoryPragmas : FilePragmas;
        cmd.ExecuteNonQuery();
    }

    public override async Task<int> ExecuteBatchNonQueryAsync(
        IReadOnlyList<SqlStatement> statements,
        IDatabaseTransaction? transaction = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(statements);
        if (statements.Count == 0)
        {
            return 0;
        }

        if (statements.Count == 1)
        {
            var single = statements[0];
            return await ExecuteNonQueryAsync(single.Sql, single.Parameters, transaction, ct).ConfigureAwait(false);
        }

        var conn = (SqliteConnection)GetOpenConnection();
        var sqliteTx = UnwrapTransaction(transaction) as SqliteTransaction;
        await using var cmd = conn.CreateCommand();
        cmd.Transaction = sqliteTx;

        var totalAffected = 0;
        string currentSql = string.Empty;
        try
        {
            for (var i = 0; i < statements.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                var stmt = statements[i];
                currentSql = stmt.Sql;
                cmd.CommandText = stmt.Sql;

                var parameters = stmt.Parameters;
                if (parameters is { Count: > 0 })
                {
                    cmd.Parameters.Clear();
                    for (var p = 0; p < parameters.Count; p++)
                    {
                        var sp = parameters[p];
                        cmd.Parameters.AddWithValue(NormalizeParameterName(sp.Name), sp.Value ?? DBNull.Value);
                    }
                }
                else if (cmd.Parameters.Count > 0)
                {
                    cmd.Parameters.Clear();
                }

                totalAffected += await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            }

            return totalAffected;
        }
        catch (DbException ex)
        {
            throw new DatabaseExecutionException($"Failed executing SQL on '{DialectName}': {ex.Message}", failedSql: currentSql, innerException: ex);
        }
    }

    public override async Task<int> ExecuteParameterizedBatchAsync(
        string sql,
        IReadOnlyList<IReadOnlyList<SqlParameterValue>> parameterSets,
        IDatabaseTransaction? transaction = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(sql);
        ArgumentNullException.ThrowIfNull(parameterSets);
        if (parameterSets.Count == 0)
        {
            return 0;
        }

        if (parameterSets.Count == 1)
        {
            return await ExecuteNonQueryAsync(sql, parameterSets[0], transaction, ct).ConfigureAwait(false);
        }

        var conn = (SqliteConnection)GetOpenConnection();
        var sqliteTx = UnwrapTransaction(transaction) as SqliteTransaction;
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        cmd.Transaction = sqliteTx;

        var firstRow = parameterSets[0];
        var boundParams = new SqliteParameter[firstRow.Count];
        for (var j = 0; j < firstRow.Count; j++)
        {
            var sp = firstRow[j];
            var dbParam = cmd.CreateParameter();
            dbParam.ParameterName = NormalizeParameterName(sp.Name);
            dbParam.Value = sp.Value ?? DBNull.Value;
            cmd.Parameters.Add(dbParam);
            boundParams[j] = dbParam;
        }

        try
        {
            cmd.Prepare();
            var totalAffected = await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);

            for (var i = 1; i < parameterSets.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                var row = parameterSets[i];
                for (var j = 0; j < boundParams.Length; j++)
                {
                    boundParams[j].Value = row[j].Value ?? DBNull.Value;
                }

                totalAffected += await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            }

            return totalAffected;
        }
        catch (DbException ex)
        {
            throw new DatabaseExecutionException($"Failed executing SQL on '{DialectName}': {ex.Message}", failedSql: sql, innerException: ex);
        }
    }
}

public sealed class SqliteDatabaseDriver : IDatabaseDriver
{
    public string DialectName => "sqlite";

    public bool CanHandle(string connectionString)
    {
        try
        {
            var parsed = JdbcUrlParser.Parse(connectionString);
            return !parsed.IsOffline && parsed.DialectName == "sqlite";
        }
        catch
        {
            return false;
        }
    }

    public IDatabaseConnection CreateConnection(string connectionString)
    {
        var parsed = JdbcUrlParser.Parse(connectionString);
        return new SqliteDatabaseConnection(parsed.ConnectionString);
    }
}
