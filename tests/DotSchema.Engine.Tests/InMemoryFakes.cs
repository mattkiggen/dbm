using System.Text;
using DotSchema.Core.Abstractions;
using DotSchema.Core.Changes;
using DotSchema.Core.Expressions;
using DotSchema.Core.Model;
using DotSchema.Core.Snapshot;
using DotSchema.Core.Sql;

namespace DotSchema.Engine.Tests;

internal sealed class FakeDatabaseTransaction : IDatabaseTransaction
{
    public bool Committed { get; private set; }
    public bool RolledBack { get; private set; }
    public bool Disposed { get; private set; }

    public Task CommitAsync(CancellationToken ct = default)
    {
        Committed = true;
        return Task.CompletedTask;
    }

    public Task RollbackAsync(CancellationToken ct = default)
    {
        RolledBack = true;
        return Task.CompletedTask;
    }

    public void Dispose() => Disposed = true;

    public ValueTask DisposeAsync()
    {
        Disposed = true;
        return ValueTask.CompletedTask;
    }
}

internal sealed class FakeDatabaseConnection : IDatabaseConnection
{
    private readonly object _sync = new();

    public string DialectName { get; set; } = "sqlite";
    public string ConnectionString { get; set; } = "Data Source=:memory:";
    public string? DatabaseProductName { get; set; } = "FakeSQLite";
    public string? DatabaseProductVersion { get; set; } = "3.45.0";
    public string CurrentUser { get; set; } = "testuser";

    public bool IsOpen { get; private set; }
    public bool ChangeLogTableExists { get; set; }
    public bool LockTableExists { get; set; }
    public List<RanChangeSet> HistoryRows { get; } = [];
    public DatabaseChangeLogLock LockRow { get; set; } = new() { Id = 1, Locked = false };
    public List<string> ExecutedSql { get; } = [];
    public List<FakeDatabaseTransaction> Transactions { get; } = [];

    public Func<string, int?>? NonQueryInterceptor { get; set; }
    public Func<string, object?>? ScalarInterceptor { get; set; }
    public Func<string, QueryResult?>? QueryInterceptor { get; set; }

    public Task OpenAsync(CancellationToken ct = default)
    {
        IsOpen = true;
        return Task.CompletedTask;
    }

    public Task<IDatabaseTransaction> BeginTransactionAsync(CancellationToken ct = default)
    {
        var tx = new FakeDatabaseTransaction();
        Transactions.Add(tx);
        return Task.FromResult<IDatabaseTransaction>(tx);
    }

    public Task<int> ExecuteNonQueryAsync(string sql, IReadOnlyList<SqlParameterValue>? parameters = null, IDatabaseTransaction? transaction = null, CancellationToken ct = default)
    {
        lock (_sync)
        {
            ExecutedSql.Add(sql);

            if (NonQueryInterceptor is not null)
            {
                var intercepted = NonQueryInterceptor(sql);
                if (intercepted.HasValue)
                {
                    return Task.FromResult(intercepted.Value);
                }
            }

            if (sql.Contains("CREATE TABLE", StringComparison.OrdinalIgnoreCase))
            {
                if (sql.Contains("DATABASECHANGELOGLOCK", StringComparison.OrdinalIgnoreCase))
                {
                    LockTableExists = true;
                }
                else if (sql.Contains("DATABASECHANGELOG", StringComparison.OrdinalIgnoreCase))
                {
                    ChangeLogTableExists = true;
                }

                return Task.FromResult(0);
            }

            if (sql.Contains("DATABASECHANGELOGLOCK", StringComparison.OrdinalIgnoreCase))
            {
                if (sql.StartsWith("INSERT", StringComparison.OrdinalIgnoreCase))
                {
                    LockRow = new DatabaseChangeLogLock { Id = 1, Locked = false };
                    return Task.FromResult(1);
                }

                if (sql.StartsWith("UPDATE", StringComparison.OrdinalIgnoreCase))
                {
                    var acquire = sql.Contains("LOCKED\" = 1", StringComparison.OrdinalIgnoreCase) ||
                                  sql.Contains("LOCKED\" = TRUE", StringComparison.OrdinalIgnoreCase);
                    if (acquire)
                    {
                        if (LockRow.Locked)
                        {
                            return Task.FromResult(0);
                        }

                        var owner = ExtractAssignedLiteral(sql, "LOCKEDBY");
                        var ts = ExtractAssignedLiteral(sql, "LOCKGRANTED");
                        LockRow = new DatabaseChangeLogLock
                        {
                            Id = 1,
                            Locked = true,
                            LockedBy = owner,
                            LockGranted = DateTimeOffset.TryParse(ts, out var dt) ? dt : DateTimeOffset.UtcNow
                        };
                        return Task.FromResult(1);
                    }

                    LockRow = new DatabaseChangeLogLock { Id = 1, Locked = false };
                    return Task.FromResult(1);
                }
            }

            if (sql.Contains("DATABASECHANGELOG", StringComparison.OrdinalIgnoreCase))
            {
                if (sql.StartsWith("INSERT", StringComparison.OrdinalIgnoreCase))
                {
                    var row = ParseHistoryInsert(sql);
                    HistoryRows.Add(row);
                    return Task.FromResult(1);
                }

                if (sql.StartsWith("UPDATE", StringComparison.OrdinalIgnoreCase))
                {
                    if (sql.Contains("SET \"MD5SUM\" = NULL", StringComparison.OrdinalIgnoreCase))
                    {
                        for (var i = 0; i < HistoryRows.Count; i++)
                        {
                            HistoryRows[i] = HistoryRows[i] with { Md5Sum = null };
                        }

                        return Task.FromResult(HistoryRows.Count);
                    }

                    var id = ExtractWhereLiteral(sql, "ID");
                    var author = ExtractWhereLiteral(sql, "AUTHOR");
                    var fileName = ExtractWhereLiteral(sql, "FILENAME");
                    var idx = HistoryRows.FindIndex(r =>
                        r.Id == id && r.Author == author && string.Equals(r.FileName, fileName, StringComparison.OrdinalIgnoreCase));
                    if (idx >= 0)
                    {
                        var existing = HistoryRows[idx];
                        var tag = ExtractAssignedLiteral(sql, "TAG") ?? existing.Tag;
                        var md5 = ExtractAssignedLiteral(sql, "MD5SUM") ?? existing.Md5Sum;
                        var execTypeStr = ExtractAssignedLiteral(sql, "EXECTYPE");
                        var depId = ExtractAssignedLiteral(sql, "DEPLOYMENT_ID") ?? existing.DeploymentId;
                        var orderStr = ExtractAssignedNumber(sql, "ORDEREXECUTED");
                        HistoryRows[idx] = existing with
                        {
                            Tag = tag,
                            Md5Sum = md5,
                            ExecType = execTypeStr is not null ? ExecTypeExtensions.ParseExecType(execTypeStr) : existing.ExecType,
                            DeploymentId = depId,
                            OrderExecuted = orderStr ?? existing.OrderExecuted
                        };
                        return Task.FromResult(1);
                    }

                    return Task.FromResult(0);
                }

                if (sql.StartsWith("DELETE", StringComparison.OrdinalIgnoreCase))
                {
                    var id = ExtractWhereLiteral(sql, "ID");
                    var author = ExtractWhereLiteral(sql, "AUTHOR");
                    var fileName = ExtractWhereLiteral(sql, "FILENAME");
                    var removed = HistoryRows.RemoveAll(r =>
                        r.Id == id && r.Author == author && string.Equals(r.FileName, fileName, StringComparison.OrdinalIgnoreCase));
                    return Task.FromResult(removed);
                }
            }

            return Task.FromResult(1);
        }
    }

    public Task<object?> ExecuteScalarAsync(string sql, IReadOnlyList<SqlParameterValue>? parameters = null, IDatabaseTransaction? transaction = null, CancellationToken ct = default)
    {
        lock (_sync)
        {
            ExecutedSql.Add(sql);

            if (ScalarInterceptor is not null)
            {
                var intercepted = ScalarInterceptor(sql);
                if (intercepted is not null)
                {
                    return Task.FromResult<object?>(intercepted);
                }
            }

            if (sql.Contains("CURRENT_USER", StringComparison.OrdinalIgnoreCase))
            {
                return Task.FromResult<object?>(CurrentUser);
            }

            if (sql.Contains("DATABASECHANGELOGLOCK", StringComparison.OrdinalIgnoreCase) && sql.Contains("COUNT(*)", StringComparison.OrdinalIgnoreCase))
            {
                return Task.FromResult<object?>(LockTableExists ? 1L : 0L);
            }

            if (sql.Contains("DATABASECHANGELOG", StringComparison.OrdinalIgnoreCase))
            {
                if (sql.Contains("MAX(", StringComparison.OrdinalIgnoreCase))
                {
                    return Task.FromResult<object?>(HistoryRows.Count == 0 ? null : HistoryRows.Max(r => r.OrderExecuted));
                }

                if (sql.Contains("COUNT(*)", StringComparison.OrdinalIgnoreCase) && sql.Contains("TAG", StringComparison.OrdinalIgnoreCase))
                {
                    var tag = ExtractWhereLiteral(sql, "TAG");
                    return Task.FromResult<object?>((long)HistoryRows.Count(r => string.Equals(r.Tag, tag, StringComparison.Ordinal)));
                }
            }

            return Task.FromResult<object?>(null);
        }
    }

    public Task<QueryResult> ExecuteQueryAsync(string sql, IReadOnlyList<SqlParameterValue>? parameters = null, IDatabaseTransaction? transaction = null, CancellationToken ct = default)
    {
        lock (_sync)
        {
            ExecutedSql.Add(sql);

            if (QueryInterceptor is not null)
            {
                var intercepted = QueryInterceptor(sql);
                if (intercepted is not null)
                {
                    return Task.FromResult(intercepted);
                }
            }

            if (sql.Contains("DATABASECHANGELOGLOCK", StringComparison.OrdinalIgnoreCase))
            {
                return Task.FromResult(new QueryResult(
                    ["ID", "LOCKED", "LOCKGRANTED", "LOCKEDBY"],
                    [[LockRow.Id, LockRow.Locked ? 1 : 0, LockRow.LockGranted?.UtcDateTime.ToString("yyyy-MM-dd HH:mm:ss"), LockRow.LockedBy]]));
            }

            if (sql.Contains("DATABASECHANGELOG", StringComparison.OrdinalIgnoreCase))
            {
                var rows = HistoryRows
                    .OrderBy(r => r.OrderExecuted)
                    .Select<RanChangeSet, IReadOnlyList<object?>>(r =>
                    [
                        r.Id, r.Author, r.FileName, r.DateExecuted.UtcDateTime.ToString("yyyy-MM-dd HH:mm:ss"),
                        r.OrderExecuted, r.ExecType.ToLiquibaseString(), r.Md5Sum, r.Description,
                        r.Comments, r.Tag, r.LiquibaseVersion, r.Contexts, r.Labels, r.DeploymentId
                    ])
                    .ToList();

                return Task.FromResult(new QueryResult(
                    ["ID", "AUTHOR", "FILENAME", "DATEEXECUTED", "ORDEREXECUTED", "EXECTYPE", "MD5SUM", "DESCRIPTION", "COMMENTS", "TAG", "LIQUIBASE", "CONTEXTS", "LABELS", "DEPLOYMENT_ID"],
                    rows));
            }

            return Task.FromResult(QueryResult.Empty);
        }
    }

    public void Dispose() => IsOpen = false;

    public ValueTask DisposeAsync()
    {
        IsOpen = false;
        return ValueTask.CompletedTask;
    }

    private static RanChangeSet ParseHistoryInsert(string sql)
    {
        var colsStart = sql.IndexOf('(') + 1;
        var colsEnd = sql.IndexOf(')', colsStart);
        var cols = sql[colsStart..colsEnd].Split(',', StringSplitOptions.TrimEntries)
            .Select(c => c.Trim('"')).ToList();

        var valuesIdx = sql.IndexOf("VALUES", StringComparison.OrdinalIgnoreCase);
        var valsStart = sql.IndexOf('(', valuesIdx) + 1;
        var valsEnd = sql.LastIndexOf(')');
        var vals = SplitSqlValues(sql[valsStart..valsEnd]);

        var map = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < Math.Min(cols.Count, vals.Count); i++)
        {
            var raw = vals[i].Trim();
            if (raw.Equals("NULL", StringComparison.OrdinalIgnoreCase))
            {
                map[cols[i]] = null;
            }
            else if (raw.StartsWith('\'') && raw.EndsWith('\''))
            {
                map[cols[i]] = raw[1..^1].Replace("''", "'", StringComparison.Ordinal);
            }
            else
            {
                map[cols[i]] = raw;
            }
        }

        var dateStr = map.GetValueOrDefault("DATEEXECUTED");
        var date = DateTimeOffset.TryParse(dateStr, out var parsedDate) ? parsedDate : DateTimeOffset.UtcNow;
        var order = int.TryParse(map.GetValueOrDefault("ORDEREXECUTED"), out var parsedOrder) ? parsedOrder : 1;

        return new RanChangeSet
        {
            Id = map.GetValueOrDefault("ID") ?? string.Empty,
            Author = map.GetValueOrDefault("AUTHOR") ?? string.Empty,
            FileName = map.GetValueOrDefault("FILENAME") ?? string.Empty,
            DateExecuted = date,
            OrderExecuted = order,
            ExecType = ExecTypeExtensions.ParseExecType(map.GetValueOrDefault("EXECTYPE")),
            Md5Sum = map.GetValueOrDefault("MD5SUM"),
            Description = map.GetValueOrDefault("DESCRIPTION"),
            Comments = map.GetValueOrDefault("COMMENTS"),
            Tag = map.GetValueOrDefault("TAG"),
            LiquibaseVersion = map.GetValueOrDefault("LIQUIBASE"),
            Contexts = map.GetValueOrDefault("CONTEXTS"),
            Labels = map.GetValueOrDefault("LABELS"),
            DeploymentId = map.GetValueOrDefault("DEPLOYMENT_ID")
        };
    }

    private static List<string> SplitSqlValues(string text)
    {
        var list = new List<string>();
        var sb = new StringBuilder();
        var inQuote = false;
        for (var i = 0; i < text.Length; i++)
        {
            var ch = text[i];
            if (ch == '\'')
            {
                sb.Append(ch);
                if (inQuote && i + 1 < text.Length && text[i + 1] == '\'')
                {
                    sb.Append(text[++i]);
                }
                else
                {
                    inQuote = !inQuote;
                }
            }
            else if (ch == ',' && !inQuote)
            {
                list.Add(sb.ToString());
                sb.Clear();
            }
            else
            {
                sb.Append(ch);
            }
        }

        if (sb.Length > 0)
        {
            list.Add(sb.ToString());
        }

        return list;
    }

    private static string? ExtractAssignedLiteral(string sql, string column)
    {
        var marker = $"\"{column}\" = '";
        var idx = sql.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
        if (idx < 0) return null;
        var start = idx + marker.Length;
        var end = sql.IndexOf('\'', start);
        return end < 0 ? null : sql[start..end];
    }

    private static int? ExtractAssignedNumber(string sql, string column)
    {
        var marker = $"\"{column}\" = ";
        var idx = sql.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
        if (idx < 0) return null;
        var start = idx + marker.Length;
        var end = start;
        while (end < sql.Length && char.IsDigit(sql[end])) end++;
        return int.TryParse(sql[start..end], out var n) ? n : null;
    }

    private static string? ExtractWhereLiteral(string sql, string column)
    {
        var whereIdx = sql.IndexOf("WHERE", StringComparison.OrdinalIgnoreCase);
        if (whereIdx < 0) return null;
        return ExtractAssignedLiteral(sql[whereIdx..], column);
    }
}

internal sealed class FakeDialect : IDatabaseDialect
{
    public string Name { get; set; } = "sqlite";
    public IReadOnlyList<string> Aliases => [Name];
    public string DefaultSchemaName => "main";
    public bool SupportsDdlTransactions { get; set; } = true;
    public bool SupportsSchemas => false;
    public bool SupportsSequences => false;

    public string QuoteIdentifier(string identifier, ObjectQuotingStrategy strategy = ObjectQuotingStrategy.Legacy) =>
        $"\"{identifier}\"";

    public string FormatTableName(string? catalogName, string? schemaName, string tableName, ObjectQuotingStrategy strategy = ObjectQuotingStrategy.Legacy) =>
        string.IsNullOrWhiteSpace(schemaName) ? QuoteIdentifier(tableName, strategy) : $"{QuoteIdentifier(schemaName, strategy)}.{QuoteIdentifier(tableName, strategy)}";

    public string MapDataType(string genericType) => genericType;

    public string FormatLiteral(object? value, LoadDataColumnType? columnType = null) => value switch
    {
        null => "NULL",
        bool b => b ? "1" : "0",
        int or long or short or decimal or double or float => Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture)!,
        _ => $"'{Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture)!.Replace("'", "''", StringComparison.Ordinal)}'"
    };

    public IReadOnlyList<SqlStatement> GenerateSql(ChangeBase change, SqlGenerationContext context)
    {
        IReadOnlyList<SqlStatement> stmts = change switch
        {
            CreateTableChange ct => [new SqlStatement($"CREATE TABLE {QuoteIdentifier(ct.TableName)} ({string.Join(", ", ct.Columns.Select(c => $"{QuoteIdentifier(c.Name)} {c.Type}"))})")],
            DropTableChange dt => [new SqlStatement($"DROP TABLE {QuoteIdentifier(dt.TableName)}")],
            AddColumnChange ac => ac.Columns.Select(c => new SqlStatement($"ALTER TABLE {QuoteIdentifier(ac.TableName)} ADD COLUMN {QuoteIdentifier(c.Name)} {c.Type}")).ToList(),
            DropColumnChange dc => [new SqlStatement($"ALTER TABLE {QuoteIdentifier(dc.TableName)} DROP COLUMN {QuoteIdentifier(dc.ColumnName ?? string.Empty)}")],
            CreateIndexChange ci => [new SqlStatement($"CREATE {(ci.Unique == true ? "UNIQUE " : string.Empty)}INDEX {QuoteIdentifier(ci.IndexName)} ON {QuoteIdentifier(ci.TableName)} ({string.Join(", ", ci.Columns.Select(c => QuoteIdentifier(c.Name)))})")],
            DropIndexChange di => [new SqlStatement($"DROP INDEX {QuoteIdentifier(di.IndexName)}")],
            CreateViewChange cv => [new SqlStatement($"CREATE VIEW {QuoteIdentifier(cv.ViewName)} AS {cv.SelectQuery}")],
            DropViewChange dv => [new SqlStatement($"DROP VIEW {QuoteIdentifier(dv.ViewName)}")],
            CreateSequenceChange cs => [new SqlStatement($"CREATE SEQUENCE {QuoteIdentifier(cs.SequenceName)}")],
            DropSequenceChange ds => [new SqlStatement($"DROP SEQUENCE {QuoteIdentifier(ds.SequenceName)}")],
            AddForeignKeyConstraintChange fk => [new SqlStatement($"ALTER TABLE {QuoteIdentifier(fk.BaseTableName)} ADD CONSTRAINT {QuoteIdentifier(fk.ConstraintName)} FOREIGN KEY ({fk.BaseColumnNames}) REFERENCES {QuoteIdentifier(fk.ReferencedTableName)} ({fk.ReferencedColumnNames})")],
            DropForeignKeyConstraintChange dfk => [new SqlStatement($"ALTER TABLE {QuoteIdentifier(dfk.BaseTableName)} DROP CONSTRAINT {QuoteIdentifier(dfk.ConstraintName)}")],
            InsertChange ins => [new SqlStatement($"INSERT INTO {QuoteIdentifier(ins.TableName)} ({string.Join(", ", ins.Columns.Select(c => QuoteIdentifier(c.Name)))}) VALUES ({string.Join(", ", ins.Columns.Select(c => FormatLiteral(c.Value ?? c.ValueNumeric)))})")],
            _ => [new SqlStatement($"-- {change.ChangeName}")]
        };

        // Intentionally mimic BaseSqlDialect behavior from board #9 to catch double-application bugs!
        if (context.ModifySqlRules is { Count: > 0 })
        {
            return ModifySqlApplier.Apply(stmts, context.ModifySqlRules, Name, context.RuntimeContexts, context.RuntimeLabelFilter, context.IsRollback);
        }

        return stmts;
    }

    public IReadOnlyList<SqlStatement> GenerateCreateChangeLogTableSql(string tableName, string? schemaName) =>
    [
        new SqlStatement(
            $"CREATE TABLE {FormatTableName(null, schemaName, tableName)} (" +
            "\"ID\" VARCHAR(255) NOT NULL, \"AUTHOR\" VARCHAR(255) NOT NULL, \"FILENAME\" VARCHAR(255) NOT NULL, " +
            "\"DATEEXECUTED\" DATETIME NOT NULL, \"ORDEREXECUTED\" INT NOT NULL, \"EXECTYPE\" VARCHAR(10) NOT NULL, " +
            "\"MD5SUM\" VARCHAR(35), \"DESCRIPTION\" VARCHAR(255), \"COMMENTS\" VARCHAR(255), \"TAG\" VARCHAR(255), " +
            "\"LIQUIBASE\" VARCHAR(20), \"CONTEXTS\" VARCHAR(255), \"LABELS\" VARCHAR(255), \"DEPLOYMENT_ID\" VARCHAR(10))")
    ];

    public IReadOnlyList<SqlStatement> GenerateCreateChangeLogLockTableSql(string lockTableName, string? schemaName) =>
    [
        new SqlStatement(
            $"CREATE TABLE {FormatTableName(null, schemaName, lockTableName)} (" +
            "\"ID\" INT NOT NULL, \"LOCKED\" BOOLEAN NOT NULL, \"LOCKGRANTED\" DATETIME, \"LOCKEDBY\" VARCHAR(255))")
    ];

    public string GetCurrentTimestampExpression() => "CURRENT_TIMESTAMP";
    public string GetCurrentUserQuery() => "SELECT CURRENT_USER";
}

internal sealed class FakeAutoRollbackGenerator : IAutoRollbackGenerator
{
    public bool SupportsAutoRollback(ChangeBase change) => change is
        CreateTableChange or AddColumnChange or CreateIndexChange or CreateViewChange or CreateSequenceChange or AddForeignKeyConstraintChange;

    public IReadOnlyList<ChangeBase>? GenerateRollbackChanges(ChangeBase change) => change switch
    {
        CreateTableChange ct => [new DropTableChange { TableName = ct.TableName, SchemaName = ct.SchemaName }],
        AddColumnChange ac => ac.Columns.Select(c => (ChangeBase)new DropColumnChange { TableName = ac.TableName, SchemaName = ac.SchemaName, ColumnName = c.Name }).ToList(),
        CreateIndexChange ci => [new DropIndexChange { TableName = ci.TableName, SchemaName = ci.SchemaName, IndexName = ci.IndexName }],
        CreateViewChange cv => [new DropViewChange { ViewName = cv.ViewName, SchemaName = cv.SchemaName }],
        CreateSequenceChange cs => [new DropSequenceChange { SequenceName = cs.SequenceName, SchemaName = cs.SchemaName }],
        AddForeignKeyConstraintChange fk => [new DropForeignKeyConstraintChange { BaseTableName = fk.BaseTableName, BaseTableSchemaName = fk.BaseTableSchemaName, ConstraintName = fk.ConstraintName }],
        _ => null
    };
}

internal sealed class FakeIntrospector(FakeDatabaseConnection conn) : ISchemaIntrospector
{
    public string DialectName => conn.DialectName;
    public DatabaseSnapshot SnapshotData { get; set; } = new() { DatabaseProductName = "FakeSQLite", DialectName = "sqlite" };

    public HashSet<string> Tables { get; } = new(StringComparer.OrdinalIgnoreCase);
    public HashSet<string> Columns { get; } = new(StringComparer.OrdinalIgnoreCase);
    public HashSet<string> Indexes { get; } = new(StringComparer.OrdinalIgnoreCase);
    public HashSet<string> Views { get; } = new(StringComparer.OrdinalIgnoreCase);
    public HashSet<string> ForeignKeys { get; } = new(StringComparer.OrdinalIgnoreCase);
    public HashSet<string> PrimaryKeys { get; } = new(StringComparer.OrdinalIgnoreCase);
    public HashSet<string> UniqueConstraints { get; } = new(StringComparer.OrdinalIgnoreCase);
    public HashSet<string> Sequences { get; } = new(StringComparer.OrdinalIgnoreCase);

    public Task<DatabaseSnapshot> SnapshotAsync(IDatabaseConnection connection, string? schemaName = null, CancellationToken ct = default) =>
        Task.FromResult(SnapshotData);

    public Task<bool> TableExistsAsync(IDatabaseConnection connection, string? schemaName, string tableName, CancellationToken ct = default)
    {
        if (tableName.Equals("DATABASECHANGELOG", StringComparison.OrdinalIgnoreCase))
            return Task.FromResult(conn.ChangeLogTableExists);
        if (tableName.Equals("DATABASECHANGELOGLOCK", StringComparison.OrdinalIgnoreCase))
            return Task.FromResult(conn.LockTableExists);
        return Task.FromResult(Tables.Contains(tableName));
    }

    public Task<bool> ColumnExistsAsync(IDatabaseConnection connection, string? schemaName, string tableName, string columnName, CancellationToken ct = default) =>
        Task.FromResult(Columns.Contains($"{tableName}.{columnName}"));

    public Task<bool> IndexExistsAsync(IDatabaseConnection connection, string? schemaName, string? tableName, string? indexName, string? columnNames = null, CancellationToken ct = default) =>
        Task.FromResult(indexName is not null && Indexes.Contains(indexName));

    public Task<bool> ViewExistsAsync(IDatabaseConnection connection, string? schemaName, string viewName, CancellationToken ct = default) =>
        Task.FromResult(Views.Contains(viewName));

    public Task<bool> ForeignKeyExistsAsync(IDatabaseConnection connection, string? schemaName, string? tableName, string foreignKeyName, CancellationToken ct = default) =>
        Task.FromResult(ForeignKeys.Contains(foreignKeyName));

    public Task<bool> PrimaryKeyExistsAsync(IDatabaseConnection connection, string? schemaName, string? tableName, string? primaryKeyName = null, CancellationToken ct = default) =>
        Task.FromResult((primaryKeyName is not null && PrimaryKeys.Contains(primaryKeyName)) || (tableName is not null && PrimaryKeys.Contains(tableName)));

    public Task<bool> UniqueConstraintExistsAsync(IDatabaseConnection connection, string? schemaName, string? tableName, string? constraintName, string? columnNames = null, CancellationToken ct = default) =>
        Task.FromResult(constraintName is not null && UniqueConstraints.Contains(constraintName));

    public Task<bool> SequenceExistsAsync(IDatabaseConnection connection, string? schemaName, string sequenceName, CancellationToken ct = default) =>
        Task.FromResult(Sequences.Contains(sequenceName));
}

internal sealed class FakeResourceAccessor : IResourceAccessor
{
    public Dictionary<string, string> Files { get; } = new(StringComparer.OrdinalIgnoreCase);

    public bool Exists(string path) => Files.ContainsKey(path);
    public string ReadAllText(string path, Encoding? encoding = null) => Files[path];
    public Stream OpenRead(string path) => new MemoryStream(Encoding.UTF8.GetBytes(Files[path]));
    public IReadOnlyList<string> ListFiles(string directoryPath, bool recursive = true, int? minDepth = null, int? maxDepth = null) =>
        Files.Keys.Where(k => k.StartsWith(directoryPath, StringComparison.OrdinalIgnoreCase)).ToList();

    public string ResolveRelativePath(string baseFilePath, string relativePath)
    {
        var dir = Path.GetDirectoryName(baseFilePath)?.Replace('\\', '/');
        return string.IsNullOrEmpty(dir) ? relativePath : $"{dir}/{relativePath}";
    }
}

internal sealed class FakeCsvReader : ICsvReader
{
    public CsvData Read(string content, char separator = ',', char quoteChar = '"', string? commentLineStartsWith = "#")
    {
        var lines = content.Replace("\r\n", "\n").Split('\n')
            .Select(l => l.Trim())
            .Where(l => l.Length > 0 && (commentLineStartsWith is null || !l.StartsWith(commentLineStartsWith, StringComparison.Ordinal)))
            .ToList();
        if (lines.Count == 0) return new CsvData([], []);
        var headers = lines[0].Split(separator).Select(h => h.Trim().Trim(quoteChar)).ToList();
        var rows = lines.Skip(1).Select<string, IReadOnlyList<string?>>(line =>
            line.Split(separator).Select(c => (string?)c.Trim().Trim(quoteChar)).ToList()).ToList();
        return new CsvData(headers, rows);
    }
}

internal sealed class FakeSerializer : IChangeLogSerializer
{
    public string Format => "xml";
    public IReadOnlyList<string> SupportedExtensions => [".xml"];
    public DatabaseChangeLog? LastSerialized { get; private set; }

    public string Serialize(DatabaseChangeLog changeLog, IDatabaseDialect? dialect = null)
    {
        LastSerialized = changeLog;
        var sb = new StringBuilder();
        sb.AppendLine("<databaseChangeLog>");
        foreach (var cs in changeLog.ChangeSets)
        {
            sb.AppendLine($"  <changeSet id=\"{cs.Id}\" author=\"{cs.Author}\">{string.Join(",", cs.Changes.Select(c => c.ChangeName))}</changeSet>");
        }
        sb.AppendLine("</databaseChangeLog>");
        return sb.ToString();
    }
}

internal sealed class FakeSerializerRegistry(FakeSerializer serializer) : IChangeLogSerializerRegistry
{
    public IReadOnlyList<string> SupportedFormats => ["xml"];
    public IChangeLogSerializer GetByFormat(string format) => serializer;
    public IChangeLogSerializer GetByFilePath(string filePath) => serializer;
    public bool TryGetByFormat(string format, out IChangeLogSerializer? result)
    {
        result = serializer;
        return true;
    }
}

internal sealed class FakePropertiesFileParser : IPropertiesFileParser
{
    public IReadOnlyDictionary<string, string> Parse(string content)
    {
        var dict = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var raw in content.Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith('#')) continue;
            var eq = line.IndexOf('=');
            if (eq > 0) dict[line[..eq].Trim()] = line[(eq + 1)..].Trim();
        }
        return dict;
    }
}

internal sealed class FakeFlowFileParser : IFlowFileParser
{
    public FlowFile? NextFlow { get; set; }
    public FlowFile Parse(string content, string? filePath = null) =>
        NextFlow ?? throw new InvalidOperationException("No fake flow configured.");
}

internal sealed class FakeChangeLogLoader : IChangeLogLoader
{
    public DatabaseChangeLog? NextChangeLog { get; set; }

    public DatabaseChangeLog Load(
        string rootChangeLogPath,
        IResourceAccessor resourceAccessor,
        PropertySubstitutor? properties = null,
        string? targetDbms = null,
        IEnumerable<string>? runtimeContexts = null,
        string? runtimeLabelFilter = null) =>
        NextChangeLog ?? throw new InvalidOperationException("No fake changelog configured.");
}

internal sealed class FakeDriver(FakeDatabaseConnection conn) : IDatabaseDriver
{
    public string DialectName => conn.DialectName;
    public bool CanHandle(string connectionString) => true;
    public IDatabaseConnection CreateConnection(string connectionString)
    {
        conn.ConnectionString = connectionString;
        return conn;
    }
}

internal sealed class FakeDialectRegistry(FakeDialect dialect) : IDatabaseDialectRegistry
{
    public IReadOnlyList<string> SupportedDialects => [dialect.Name];
    public IDatabaseDialect GetByName(string name) => dialect;
    public bool TryGetByName(string name, out IDatabaseDialect? d)
    {
        d = dialect;
        return true;
    }
    public IDatabaseDialect DetectFromConnectionString(string connectionString) => dialect;
}

internal sealed class FakeDriverRegistry(FakeDriver driver) : IDatabaseDriverRegistry
{
    public IDatabaseDriver GetDriver(string connectionString, string? explicitDialect = null) => driver;
    public bool TryGetDriver(string connectionString, string? explicitDialect, out IDatabaseDriver? d)
    {
        d = driver;
        return true;
    }
}

internal sealed class FakeIntrospectorRegistry(FakeIntrospector introspector) : ISchemaIntrospectorRegistry
{
    public ISchemaIntrospector GetByDialect(string dialectName) => introspector;
    public bool TryGetByDialect(string dialectName, out ISchemaIntrospector? i)
    {
        i = introspector;
        return true;
    }
}

internal sealed class EngineTestHarness
{
    public FakeDatabaseConnection Connection { get; } = new();
    public FakeDialect Dialect { get; } = new();
    public FakeIntrospector Introspector { get; }
    public FakeResourceAccessor Resources { get; } = new();
    public FakeChangeLogLoader Loader { get; } = new();
    public FakeSerializer Serializer { get; } = new();
    public FakeFlowFileParser FlowParser { get; } = new();
    public FakeAutoRollbackGenerator AutoRollback { get; } = new();
    public CustomExtensionRegistry Extensions { get; } = new();
    public IDotSchemaService Service { get; }

    public EngineTestHarness()
    {
        Introspector = new FakeIntrospector(Connection);
        var parsers = new ParserServices(
            Resources,
            [],
            Loader,
            new FakeSerializerRegistry(Serializer),
            new FakeCsvReader(),
            new FakePropertiesFileParser(),
            FlowParser);
        var dialects = new DialectServices(
            new FakeDialectRegistry(Dialect),
            new FakeDriverRegistry(new FakeDriver(Connection)),
            new FakeIntrospectorRegistry(Introspector),
            AutoRollback);
        Service = DotSchemaEngineFactory.Create(parsers, dialects, Extensions);
    }

    public DotSchemaConfiguration Config(string? changeLogFile = "db/changelog.xml") => new()
    {
        Url = "Data Source=:memory:",
        Dialect = "sqlite",
        ChangeLogFile = changeLogFile,
        LockWaitTimeSeconds = 1,
        LockPollRateSeconds = 0
    };
}
