using System.Globalization;
using DotSchema.Core.Abstractions;
using DotSchema.Core.Exceptions;
using DotSchema.Core.Model;
using DotSchema.Core.Sql;

namespace DotSchema.Engine;

/// <summary>
/// Manages the Liquibase-compatible <c>DATABASECHANGELOGLOCK</c> table with atomic acquisition,
/// timeout/poll retry, release, and lock inspection.
/// </summary>
public sealed class LockService
{
    public const int DefaultLockId = 1;

    public string GetQualifiedLockTableName(DotSchemaConfiguration config, IDatabaseDialect dialect)
    {
        var schema = config.LiquibaseSchemaName ?? config.DefaultSchemaName;
        var catalog = config.LiquibaseCatalogName ?? config.DefaultCatalogName;
        return dialect.FormatTableName(catalog, schema, config.ChangeLogLockTableName);
    }

    public IReadOnlyList<SqlStatement> GetCreateLockTableSql(DotSchemaConfiguration config, IDatabaseDialect dialect)
    {
        var schema = config.LiquibaseSchemaName ?? config.DefaultSchemaName;
        return dialect.GenerateCreateChangeLogLockTableSql(config.ChangeLogLockTableName, schema);
    }

    public async Task EnsureLockTableExistsAsync(
        IDatabaseConnection connection,
        IDatabaseDialect dialect,
        ISchemaIntrospector introspector,
        DotSchemaConfiguration config,
        CancellationToken ct = default)
    {
        var schema = config.LiquibaseSchemaName ?? config.DefaultSchemaName;
        var exists = await introspector.TableExistsAsync(connection, schema, config.ChangeLogLockTableName, ct);
        if (!exists)
        {
            var statements = dialect.GenerateCreateChangeLogLockTableSql(config.ChangeLogLockTableName, schema);
            foreach (var stmt in statements)
            {
                await connection.ExecuteNonQueryAsync(stmt.Sql, stmt.Parameters, transaction: null, ct);
            }
        }

        var table = GetQualifiedLockTableName(config, dialect);
        var checkSql = $"SELECT COUNT(*) FROM {table} WHERE {dialect.QuoteIdentifier("ID")} = {DefaultLockId}";
        var count = ToInt64(await connection.ExecuteScalarAsync(checkSql, ct: ct));
        if (count == 0)
        {
            var initSql =
                $"INSERT INTO {table} ({dialect.QuoteIdentifier("ID")}, {dialect.QuoteIdentifier("LOCKED")}) " +
                $"VALUES ({DefaultLockId}, {dialect.FormatLiteral(false, Core.Changes.LoadDataColumnType.Boolean)})";
            try
            {
                await connection.ExecuteNonQueryAsync(initSql, ct: ct);
            }
            catch
            {
                // Another process may have inserted row ID=1 concurrently.
            }
        }
    }

    public async Task AcquireLockAsync(
        IDatabaseConnection connection,
        IDatabaseDialect dialect,
        ISchemaIntrospector introspector,
        DotSchemaConfiguration config,
        CancellationToken ct = default)
    {
        await EnsureLockTableExistsAsync(connection, dialect, introspector, config, ct);

        var timeout = TimeSpan.FromSeconds(Math.Max(0, config.LockWaitTimeSeconds));
        var pollRate = TimeSpan.FromSeconds(Math.Max(0.05, config.LockPollRateSeconds));
        var deadline = DateTimeOffset.UtcNow + timeout;
        var lockedBy = BuildLockOwner();

        while (true)
        {
            ct.ThrowIfCancellationRequested();

            var acquireSql = BuildAcquireLockSql(config, dialect, lockedBy);
            var updated = await connection.ExecuteNonQueryAsync(acquireSql.Sql, acquireSql.Parameters, transaction: null, ct);
            if (updated == 1)
            {
                return;
            }

            var locks = await ListLocksInternalAsync(connection, dialect, config, ct);
            var current = locks.FirstOrDefault(l => l.Id == DefaultLockId);
            if (current is null)
            {
                await EnsureLockTableExistsAsync(connection, dialect, introspector, config, ct);
                continue;
            }

            if (!current.Locked)
            {
                continue;
            }

            var now = DateTimeOffset.UtcNow;
            if (now >= deadline)
            {
                throw new LockException(
                    $"Could not acquire change log lock. Currently locked by '{current.LockedBy ?? "unknown"}' since {current.LockGranted?.ToString("u", CultureInfo.InvariantCulture) ?? "unknown"}.",
                    current.LockedBy,
                    current.LockGranted);
            }

            var remaining = deadline - now;
            var delay = remaining < pollRate ? remaining : pollRate;
            if (delay > TimeSpan.Zero)
            {
                await Task.Delay(delay, ct);
            }
        }
    }

    public async Task<LockScope> AcquireScopeAsync(
        IDatabaseConnection connection,
        IDatabaseDialect dialect,
        ISchemaIntrospector introspector,
        DotSchemaConfiguration config,
        CancellationToken ct = default)
    {
        await AcquireLockAsync(connection, dialect, introspector, config, ct);
        return new LockScope(this, connection, dialect, config);
    }

    public async Task ReleaseLockAsync(
        IDatabaseConnection connection,
        IDatabaseDialect dialect,
        DotSchemaConfiguration config,
        CancellationToken ct = default)
    {
        var sql = BuildReleaseLockSql(config, dialect);
        await connection.ExecuteNonQueryAsync(sql.Sql, sql.Parameters, transaction: null, ct);
    }

    public async Task<IReadOnlyList<DatabaseChangeLogLock>> ListLocksAsync(
        IDatabaseConnection connection,
        IDatabaseDialect dialect,
        ISchemaIntrospector introspector,
        DotSchemaConfiguration config,
        CancellationToken ct = default)
    {
        await EnsureLockTableExistsAsync(connection, dialect, introspector, config, ct);
        return await ListLocksInternalAsync(connection, dialect, config, ct);
    }

    public SqlStatement BuildAcquireLockSql(
        DotSchemaConfiguration config,
        IDatabaseDialect dialect,
        string? lockedBy = null,
        DateTimeOffset? lockGranted = null)
    {
        var table = GetQualifiedLockTableName(config, dialect);
        var ts = (lockGranted ?? DateTimeOffset.UtcNow).UtcDateTime.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
        var owner = lockedBy ?? BuildLockOwner();
        var sql =
            $"UPDATE {table} SET " +
            $"{dialect.QuoteIdentifier("LOCKED")} = {dialect.FormatLiteral(true, Core.Changes.LoadDataColumnType.Boolean)}, " +
            $"{dialect.QuoteIdentifier("LOCKGRANTED")} = {dialect.FormatLiteral(ts, Core.Changes.LoadDataColumnType.Date)}, " +
            $"{dialect.QuoteIdentifier("LOCKEDBY")} = {dialect.FormatLiteral(owner)} " +
            $"WHERE {dialect.QuoteIdentifier("ID")} = {DefaultLockId} " +
            $"AND {dialect.QuoteIdentifier("LOCKED")} = {dialect.FormatLiteral(false, Core.Changes.LoadDataColumnType.Boolean)}";
        return new SqlStatement(sql);
    }

    public SqlStatement BuildReleaseLockSql(DotSchemaConfiguration config, IDatabaseDialect dialect)
    {
        var table = GetQualifiedLockTableName(config, dialect);
        var sql =
            $"UPDATE {table} SET " +
            $"{dialect.QuoteIdentifier("LOCKED")} = {dialect.FormatLiteral(false, Core.Changes.LoadDataColumnType.Boolean)}, " +
            $"{dialect.QuoteIdentifier("LOCKGRANTED")} = NULL, " +
            $"{dialect.QuoteIdentifier("LOCKEDBY")} = NULL " +
            $"WHERE {dialect.QuoteIdentifier("ID")} = {DefaultLockId}";
        return new SqlStatement(sql);
    }

    private async Task<IReadOnlyList<DatabaseChangeLogLock>> ListLocksInternalAsync(
        IDatabaseConnection connection,
        IDatabaseDialect dialect,
        DotSchemaConfiguration config,
        CancellationToken ct)
    {
        var table = GetQualifiedLockTableName(config, dialect);
        var sql =
            $"SELECT {dialect.QuoteIdentifier("ID")}, " +
            $"{dialect.QuoteIdentifier("LOCKED")}, " +
            $"{dialect.QuoteIdentifier("LOCKGRANTED")}, " +
            $"{dialect.QuoteIdentifier("LOCKEDBY")} " +
            $"FROM {table} ORDER BY {dialect.QuoteIdentifier("ID")} ASC";

        var result = await connection.ExecuteQueryAsync(sql, ct: ct);
        var locks = new List<DatabaseChangeLogLock>(result.Rows.Count);
        for (var i = 0; i < result.Rows.Count; i++)
        {
            locks.Add(new DatabaseChangeLogLock
            {
                Id = result.GetInt32(i, "ID", DefaultLockId),
                Locked = result.GetBoolean(i, "LOCKED"),
                LockGranted = ParseNullableDateTimeOffset(result.GetValue(i, "LOCKGRANTED")),
                LockedBy = result.GetString(i, "LOCKEDBY")
            });
        }

        return locks;
    }

    private static string BuildLockOwner()
    {
        var host = "localhost";
        try
        {
            host = Environment.MachineName;
        }
        catch
        {
            // Ignore in restricted environments.
        }

        return $"{host} (pid {Environment.ProcessId})";
    }

    private static long ToInt64(object? value)
    {
        if (value is null || value == DBNull.Value)
        {
            return 0;
        }

        return value switch
        {
            long l => l,
            int i => i,
            short s => s,
            byte b => b,
            decimal d => (long)d,
            _ => long.TryParse(Convert.ToString(value, CultureInfo.InvariantCulture), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed)
                ? parsed
                : 0
        };
    }

    private static DateTimeOffset? ParseNullableDateTimeOffset(object? raw)
    {
        if (raw is null || raw == DBNull.Value)
        {
            return null;
        }

        if (raw is DateTimeOffset dto)
        {
            return dto;
        }

        if (raw is DateTime dt)
        {
            return dt.Kind == DateTimeKind.Unspecified
                ? new DateTimeOffset(DateTime.SpecifyKind(dt, DateTimeKind.Utc))
                : new DateTimeOffset(dt);
        }

        var text = Convert.ToString(raw, CultureInfo.InvariantCulture);
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        return DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var parsed)
            ? parsed
            : null;
    }

    public sealed class LockScope : IAsyncDisposable
    {
        private readonly LockService _lockService;
        private readonly IDatabaseConnection _connection;
        private readonly IDatabaseDialect _dialect;
        private readonly DotSchemaConfiguration _config;
        private bool _released;

        internal LockScope(
            LockService lockService,
            IDatabaseConnection connection,
            IDatabaseDialect dialect,
            DotSchemaConfiguration config)
        {
            _lockService = lockService;
            _connection = connection;
            _dialect = dialect;
            _config = config;
        }

        public async ValueTask DisposeAsync()
        {
            if (_released)
            {
                return;
            }

            _released = true;
            try
            {
                await _lockService.ReleaseLockAsync(_connection, _dialect, _config);
            }
            catch
            {
                // Avoid masking the original exception during unwind.
            }
        }
    }
}
