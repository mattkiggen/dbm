using System.Globalization;
using Dbm.Core.Changes;
using Dbm.Core.Model;
using Dbm.Core.Snapshot;
using Dbm.Core.Sql;

namespace Dbm.Core.Abstractions;

public sealed record SqlGenerationContext
{
    public ObjectQuotingStrategy QuotingStrategy { get; init; } = ObjectQuotingStrategy.Legacy;
    public string? DefaultSchemaName { get; init; }
    public string? DefaultCatalogName { get; init; }
    public IResourceAccessor? ResourceAccessor { get; init; }
    public ICsvReader? CsvReader { get; init; }
    public string? ChangeLogPhysicalFilePath { get; init; }
    public IReadOnlyList<ModifySqlRule>? ModifySqlRules { get; init; }
    public IEnumerable<string>? RuntimeContexts { get; init; }
    public string? RuntimeLabelFilter { get; init; }
    public bool IsRollback { get; init; }
    public CustomExtensionRegistry? CustomExtensions { get; init; }
}

public interface IDatabaseDialect
{
    string Name { get; }
    IReadOnlyList<string> Aliases { get; }
    string DefaultSchemaName { get; }
    bool SupportsDdlTransactions { get; }
    bool SupportsSchemas { get; }
    bool SupportsSequences { get; }

    string QuoteIdentifier(string identifier, ObjectQuotingStrategy strategy = ObjectQuotingStrategy.Legacy);
    string FormatTableName(string? catalogName, string? schemaName, string tableName, ObjectQuotingStrategy strategy = ObjectQuotingStrategy.Legacy);
    string MapDataType(string genericType);
    string FormatLiteral(object? value, LoadDataColumnType? columnType = null);
    IReadOnlyList<SqlStatement> GenerateSql(ChangeBase change, SqlGenerationContext context);
    IReadOnlyList<SqlStatement> GenerateCreateChangeLogTableSql(string tableName, string? schemaName);
    IReadOnlyList<SqlStatement> GenerateCreateChangeLogLockTableSql(string lockTableName, string? schemaName);
    string GetCurrentTimestampExpression();
    string GetCurrentUserQuery();

    bool SupportsSavepoints => false;
    string GenerateSavepointSql(string savepointName) => $"SAVEPOINT {savepointName}";
    string GenerateReleaseSavepointSql(string savepointName) => $"RELEASE SAVEPOINT {savepointName}";
    string GenerateRollbackToSavepointSql(string savepointName) => $"ROLLBACK TO SAVEPOINT {savepointName}";
    int MaxBatchInsertRows => 1;
    bool SupportsNativeUpsert => false;
    string? GenerateUpsertSql(
        string qualifiedTable,
        IReadOnlyList<string> allQuotedColumns,
        IReadOnlyList<string> pkQuotedColumns,
        IReadOnlyList<string> updateQuotedColumns,
        IReadOnlyList<string> valuePlaceholders) => null;

    string? GenerateSetDefaultSchemaSql(string schemaName) => null;
}

public interface IDatabaseDialectRegistry
{
    IDatabaseDialect GetByName(string name);
    bool TryGetByName(string name, out IDatabaseDialect? dialect);
    IDatabaseDialect DetectFromConnectionString(string connectionString);
    IReadOnlyList<string> SupportedDialects { get; }
}

public interface IAutoRollbackGenerator
{
    bool SupportsAutoRollback(ChangeBase change);
    IReadOnlyList<ChangeBase>? GenerateRollbackChanges(ChangeBase change);
}

public sealed record QueryResult(
    IReadOnlyList<string> Columns,
    IReadOnlyList<IReadOnlyList<object?>> Rows)
{
    private const int MapThreshold = 4;
    private Dictionary<string, int>? _columnIndexMap;

    public static QueryResult Empty { get; } = new([], []);

    public bool Equals(QueryResult? other)
    {
        if (ReferenceEquals(this, other))
        {
            return true;
        }

        if (other is null)
        {
            return false;
        }

        return EqualityComparer<IReadOnlyList<string>>.Default.Equals(Columns, other.Columns) &&
               EqualityComparer<IReadOnlyList<IReadOnlyList<object?>>>.Default.Equals(Rows, other.Rows);
    }

    public override int GetHashCode() => HashCode.Combine(Columns, Rows);

    public int GetColumnIndex(string columnName)
    {
        var count = Columns.Count;
        if (count == 0)
        {
            return -1;
        }

        if (count <= MapThreshold)
        {
            for (var i = 0; i < count; i++)
            {
                if (Columns[i].Equals(columnName, StringComparison.OrdinalIgnoreCase))
                {
                    return i;
                }
            }

            return -1;
        }

        var map = _columnIndexMap;
        if (map is null)
        {
            map = new Dictionary<string, int>(count, StringComparer.OrdinalIgnoreCase);
            for (var i = 0; i < count; i++)
            {
                map.TryAdd(Columns[i], i);
            }

            _columnIndexMap = map;
        }

        return map.TryGetValue(columnName, out var index) ? index : -1;
    }

    public object? GetValue(int rowIndex, string columnName)
    {
        var idx = GetColumnIndex(columnName);
        if (idx < 0 || rowIndex < 0 || rowIndex >= Rows.Count || idx >= Rows[rowIndex].Count)
        {
            return null;
        }

        return Rows[rowIndex][idx];
    }

    public string? GetString(int rowIndex, string columnName)
    {
        var value = GetValue(rowIndex, columnName);
        return value is null || value == DBNull.Value ? null : Convert.ToString(value, CultureInfo.InvariantCulture);
    }

    public int GetInt32(int rowIndex, string columnName, int defaultValue = 0)
    {
        var value = GetValue(rowIndex, columnName);
        if (value is null || value == DBNull.Value)
        {
            return defaultValue;
        }

        return value switch
        {
            int i => i,
            long l => (int)l,
            short s => s,
            byte b => b,
            _ => int.TryParse(Convert.ToString(value, CultureInfo.InvariantCulture), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed)
                ? parsed
                : defaultValue
        };
    }

    public long GetInt64(int rowIndex, string columnName, long defaultValue = 0)
    {
        var value = GetValue(rowIndex, columnName);
        if (value is null || value == DBNull.Value)
        {
            return defaultValue;
        }

        return value switch
        {
            long l => l,
            int i => i,
            short s => s,
            byte b => b,
            _ => long.TryParse(Convert.ToString(value, CultureInfo.InvariantCulture), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed)
                ? parsed
                : defaultValue
        };
    }

    public bool GetBoolean(int rowIndex, string columnName, bool defaultValue = false)
    {
        var value = GetValue(rowIndex, columnName);
        if (value is null || value == DBNull.Value)
        {
            return defaultValue;
        }

        return value switch
        {
            bool b => b,
            int i => i != 0,
            long l => l != 0,
            short s => s != 0,
            byte bt => bt != 0,
            string str => str.Equals("true", StringComparison.OrdinalIgnoreCase) || str == "1" || str.Equals("t", StringComparison.OrdinalIgnoreCase),
            _ => defaultValue
        };
    }
}

public interface IDatabaseTransaction : IAsyncDisposable, IDisposable
{
    Task CommitAsync(CancellationToken ct = default);
    Task RollbackAsync(CancellationToken ct = default);
}

public interface IDatabaseConnection : IAsyncDisposable, IDisposable
{
    string DialectName { get; }
    string ConnectionString { get; }
    string? DatabaseProductName { get; }
    string? DatabaseProductVersion { get; }

    Task OpenAsync(CancellationToken ct = default);
    Task<IDatabaseTransaction> BeginTransactionAsync(CancellationToken ct = default);
    Task<int> ExecuteNonQueryAsync(string sql, IReadOnlyList<SqlParameterValue>? parameters = null, IDatabaseTransaction? transaction = null, CancellationToken ct = default);
    Task<object?> ExecuteScalarAsync(string sql, IReadOnlyList<SqlParameterValue>? parameters = null, IDatabaseTransaction? transaction = null, CancellationToken ct = default);
    Task<QueryResult> ExecuteQueryAsync(string sql, IReadOnlyList<SqlParameterValue>? parameters = null, IDatabaseTransaction? transaction = null, CancellationToken ct = default);

    async Task<int> ExecuteBatchNonQueryAsync(
        IReadOnlyList<SqlStatement> statements,
        IDatabaseTransaction? transaction = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(statements);
        var totalAffected = 0;
        for (var i = 0; i < statements.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var stmt = statements[i];
            totalAffected += await ExecuteNonQueryAsync(stmt.Sql, stmt.Parameters, transaction, ct).ConfigureAwait(false);
        }

        return totalAffected;
    }

    async Task<int> ExecuteParameterizedBatchAsync(
        string sql,
        IReadOnlyList<IReadOnlyList<SqlParameterValue>> parameterSets,
        IDatabaseTransaction? transaction = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(sql);
        ArgumentNullException.ThrowIfNull(parameterSets);
        var totalAffected = 0;
        for (var i = 0; i < parameterSets.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            totalAffected += await ExecuteNonQueryAsync(sql, parameterSets[i], transaction, ct).ConfigureAwait(false);
        }

        return totalAffected;
    }
}

public interface IDatabaseDriver
{
    string DialectName { get; }
    bool CanHandle(string connectionString);
    IDatabaseConnection CreateConnection(string connectionString);
}

public interface IDatabaseDriverRegistry
{
    IDatabaseDriver GetDriver(string connectionString, string? explicitDialect = null);
    bool TryGetDriver(string connectionString, string? explicitDialect, out IDatabaseDriver? driver);
}

public interface ISchemaIntrospector
{
    string DialectName { get; }
    Task<DatabaseSnapshot> SnapshotAsync(IDatabaseConnection connection, string? schemaName = null, CancellationToken ct = default);
    Task<bool> TableExistsAsync(IDatabaseConnection connection, string? schemaName, string tableName, CancellationToken ct = default);
    Task<bool> ColumnExistsAsync(IDatabaseConnection connection, string? schemaName, string tableName, string columnName, CancellationToken ct = default);
    Task<bool> IndexExistsAsync(IDatabaseConnection connection, string? schemaName, string? tableName, string? indexName, string? columnNames = null, CancellationToken ct = default);
    Task<bool> ViewExistsAsync(IDatabaseConnection connection, string? schemaName, string viewName, CancellationToken ct = default);
    Task<bool> ForeignKeyExistsAsync(IDatabaseConnection connection, string? schemaName, string? tableName, string foreignKeyName, CancellationToken ct = default);
    Task<bool> PrimaryKeyExistsAsync(IDatabaseConnection connection, string? schemaName, string? tableName, string? primaryKeyName = null, CancellationToken ct = default);
    Task<bool> UniqueConstraintExistsAsync(IDatabaseConnection connection, string? schemaName, string? tableName, string? constraintName, string? columnNames = null, CancellationToken ct = default);
    Task<bool> SequenceExistsAsync(IDatabaseConnection connection, string? schemaName, string sequenceName, CancellationToken ct = default);
}

public interface ISchemaIntrospectorRegistry
{
    ISchemaIntrospector GetByDialect(string dialectName);
    bool TryGetByDialect(string dialectName, out ISchemaIntrospector? introspector);
}

public sealed record DialectServices(
    IDatabaseDialectRegistry DialectRegistry,
    IDatabaseDriverRegistry DriverRegistry,
    ISchemaIntrospectorRegistry IntrospectorRegistry,
    IAutoRollbackGenerator AutoRollbackGenerator);
