using System.Data;
using System.Data.Common;
using Dbm.Core.Abstractions;
using Dbm.Core.Exceptions;
using Dbm.Core.Sql;

namespace Dbm.Dialects.Drivers;

public abstract class AdoNetDatabaseConnectionBase : IDatabaseConnection
{
    private DbConnection? _connection;
    private bool _disposed;

    public abstract string DialectName { get; }
    public string ConnectionString { get; }
    public virtual string? DatabaseProductName => _connection?.ServerVersion is not null ? DialectName : null;
    public virtual string? DatabaseProductVersion => _connection?.ServerVersion;

    protected AdoNetDatabaseConnectionBase(string connectionString)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
        ConnectionString = connectionString;
    }

    protected abstract DbConnection CreateDbConnection(string connectionString);

    protected virtual void OnOpened(DbConnection connection)
    {
    }

    protected virtual string NormalizeParameterName(string name)
    {
        var trimmed = name.Trim();
        return trimmed.StartsWith('@') || trimmed.StartsWith(':') || trimmed.StartsWith('$')
            ? trimmed
            : $"@{trimmed}";
    }

    protected DbConnection GetOpenConnection()
    {
        if (_connection is null || _connection.State != ConnectionState.Open)
        {
            throw new DatabaseExecutionException($"Connection for dialect '{DialectName}' is not open.");
        }

        return _connection;
    }

    public virtual async Task OpenAsync(CancellationToken ct = default)
    {
        if (_connection is { State: ConnectionState.Open })
        {
            return;
        }

        _connection ??= CreateDbConnection(ConnectionString);
        await _connection.OpenAsync(ct).ConfigureAwait(false);
        OnOpened(_connection);
    }

    public virtual async Task<IDatabaseTransaction> BeginTransactionAsync(CancellationToken ct = default)
    {
        var conn = GetOpenConnection();
        var tx = await conn.BeginTransactionAsync(ct).ConfigureAwait(false);
        return new AdoNetTransaction(tx);
    }

    public virtual async Task<int> ExecuteNonQueryAsync(
        string sql,
        IReadOnlyList<SqlParameterValue>? parameters = null,
        IDatabaseTransaction? transaction = null,
        CancellationToken ct = default)
    {
        var conn = GetOpenConnection();
        await using var cmd = CreateCommand(conn, sql, parameters, transaction);
        try
        {
            return await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }
        catch (DbException ex)
        {
            throw new DatabaseExecutionException($"Failed executing SQL on '{DialectName}': {ex.Message}", failedSql: sql, innerException: ex);
        }
    }

    public virtual async Task<object?> ExecuteScalarAsync(
        string sql,
        IReadOnlyList<SqlParameterValue>? parameters = null,
        IDatabaseTransaction? transaction = null,
        CancellationToken ct = default)
    {
        var conn = GetOpenConnection();
        await using var cmd = CreateCommand(conn, sql, parameters, transaction);
        try
        {
            var result = await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false);
            return result == DBNull.Value ? null : result;
        }
        catch (DbException ex)
        {
            throw new DatabaseExecutionException($"Failed executing scalar SQL on '{DialectName}': {ex.Message}", failedSql: sql, innerException: ex);
        }
    }

    public virtual async Task<QueryResult> ExecuteQueryAsync(
        string sql,
        IReadOnlyList<SqlParameterValue>? parameters = null,
        IDatabaseTransaction? transaction = null,
        CancellationToken ct = default)
    {
        var conn = GetOpenConnection();
        await using var cmd = CreateCommand(conn, sql, parameters, transaction);
        try
        {
            await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            var colCount = reader.FieldCount;
            var columns = new string[colCount];
            for (var i = 0; i < colCount; i++)
            {
                columns[i] = reader.GetName(i);
            }

            var rows = new List<IReadOnlyList<object?>>();
            while (await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                var row = new object?[colCount];
                for (var i = 0; i < colCount; i++)
                {
                    row[i] = reader.IsDBNull(i) ? null : reader.GetValue(i);
                }

                rows.Add(row);
            }

            return rows.Count == 0 ? new QueryResult(columns, []) : new QueryResult(columns, rows);
        }
        catch (DbException ex)
        {
            throw new DatabaseExecutionException($"Failed executing query SQL on '{DialectName}': {ex.Message}", failedSql: sql, innerException: ex);
        }
    }

    public virtual async Task<int> ExecuteBatchNonQueryAsync(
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

        var conn = GetOpenConnection();
        var dbTx = UnwrapTransaction(transaction);

        if (conn.CanCreateBatch)
        {
            await using var batch = conn.CreateBatch();
            batch.Transaction = dbTx;
            for (var i = 0; i < statements.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                var stmt = statements[i];
                var batchCmd = batch.CreateBatchCommand();
                batchCmd.CommandText = stmt.Sql;
                if (stmt.Parameters is { Count: > 0 } ps)
                {
                    for (var p = 0; p < ps.Count; p++)
                    {
                        var sp = ps[p];
                        var dbParam = batchCmd.CreateParameter();
                        dbParam.ParameterName = NormalizeParameterName(sp.Name);
                        dbParam.Value = sp.Value ?? DBNull.Value;
                        batchCmd.Parameters.Add(dbParam);
                    }
                }

                batch.BatchCommands.Add(batchCmd);
            }

            try
            {
                return await batch.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            }
            catch (DbException ex)
            {
                throw new DatabaseExecutionException(
                    $"Failed executing batch SQL on '{DialectName}': {ex.Message}",
                    failedSql: BuildBatchFailurePreview(statements),
                    innerException: ex);
            }
        }

        await using var cmd = conn.CreateCommand();
        cmd.Transaction = dbTx;
        var totalAffected = 0;
        var currentSql = string.Empty;
        try
        {
            for (var i = 0; i < statements.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                var stmt = statements[i];
                currentSql = stmt.Sql;
                cmd.CommandText = stmt.Sql;
                cmd.Parameters.Clear();

                if (stmt.Parameters is { Count: > 0 } ps)
                {
                    for (var p = 0; p < ps.Count; p++)
                    {
                        var sp = ps[p];
                        var dbParam = cmd.CreateParameter();
                        dbParam.ParameterName = NormalizeParameterName(sp.Name);
                        dbParam.Value = sp.Value ?? DBNull.Value;
                        cmd.Parameters.Add(dbParam);
                    }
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

    public virtual async Task<int> ExecuteParameterizedBatchAsync(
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

        var conn = GetOpenConnection();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        cmd.Transaction = UnwrapTransaction(transaction);

        var firstRow = parameterSets[0];
        var boundParams = new DbParameter[firstRow.Count];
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
            await cmd.PrepareAsync(ct).ConfigureAwait(false);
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

    protected static DbTransaction? UnwrapTransaction(IDatabaseTransaction? transaction) =>
        transaction is AdoNetTransaction adoTx ? adoTx.InnerTransaction : null;

    private static string BuildBatchFailurePreview(IReadOnlyList<SqlStatement> statements)
    {
        const int maxLength = 500;
        var sb = new System.Text.StringBuilder();
        for (var i = 0; i < statements.Count; i++)
        {
            var sql = statements[i].Sql;
            if (sql.StartsWith("SAVEPOINT ", StringComparison.OrdinalIgnoreCase) ||
                sql.StartsWith("RELEASE SAVEPOINT ", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (sb.Length > 0)
            {
                sb.Append('\n');
            }

            var remaining = maxLength - sb.Length;
            if (remaining <= 0)
            {
                break;
            }

            if (sql.Length <= remaining)
            {
                sb.Append(sql);
            }
            else
            {
                sb.Append(sql, 0, remaining).Append("...");
                break;
            }
        }

        return sb.Length > 0 ? sb.ToString() : statements[0].Sql;
    }

    private DbCommand CreateCommand(
        DbConnection conn,
        string sql,
        IReadOnlyList<SqlParameterValue>? parameters,
        IDatabaseTransaction? transaction)
    {
        var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        cmd.Transaction = UnwrapTransaction(transaction);

        if (parameters is { Count: > 0 })
        {
            for (var i = 0; i < parameters.Count; i++)
            {
                var p = parameters[i];
                var dbParam = cmd.CreateParameter();
                dbParam.ParameterName = NormalizeParameterName(p.Name);
                dbParam.Value = p.Value ?? DBNull.Value;
                cmd.Parameters.Add(dbParam);
            }
        }

        return cmd;
    }

    public virtual void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _connection?.Dispose();
        _connection = null;
        GC.SuppressFinalize(this);
    }

    public virtual async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        if (_connection is not null)
        {
            await _connection.DisposeAsync().ConfigureAwait(false);
            _connection = null;
        }

        GC.SuppressFinalize(this);
    }

    private sealed class AdoNetTransaction(DbTransaction inner) : IDatabaseTransaction
    {
        public DbTransaction InnerTransaction { get; } = inner;

        public Task CommitAsync(CancellationToken ct = default) => InnerTransaction.CommitAsync(ct);

        public Task RollbackAsync(CancellationToken ct = default) => InnerTransaction.RollbackAsync(ct);

        public void Dispose() => InnerTransaction.Dispose();

        public ValueTask DisposeAsync() => InnerTransaction.DisposeAsync();
    }
}
