using System.Data;
using System.Data.Common;
using DotSchema.Core.Abstractions;
using DotSchema.Core.Exceptions;
using DotSchema.Core.Sql;

namespace DotSchema.Dialects.Drivers;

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

            return new QueryResult(columns, rows);
        }
        catch (DbException ex)
        {
            throw new DatabaseExecutionException($"Failed executing query SQL on '{DialectName}': {ex.Message}", failedSql: sql, innerException: ex);
        }
    }

    private DbCommand CreateCommand(
        DbConnection conn,
        string sql,
        IReadOnlyList<SqlParameterValue>? parameters,
        IDatabaseTransaction? transaction)
    {
        var cmd = conn.CreateCommand();
        cmd.CommandText = sql;

        if (transaction is AdoNetTransaction adoTx)
        {
            cmd.Transaction = adoTx.InnerTransaction;
        }

        if (parameters is { Count: > 0 })
        {
            foreach (var p in parameters)
            {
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
