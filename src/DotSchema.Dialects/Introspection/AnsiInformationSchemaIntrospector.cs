using DotSchema.Core.Abstractions;
using DotSchema.Core.Snapshot;
using DotSchema.Core.Sql;

namespace DotSchema.Dialects.Introspection;

/// <summary>
/// Generic ANSI <c>INFORMATION_SCHEMA</c> introspector for MySQL, MariaDB, MSSQL, H2, and similar databases.
/// </summary>
public sealed class AnsiInformationSchemaIntrospector(string dialectName) : ISchemaIntrospector
{
    public string DialectName => dialectName;

    public async Task<DatabaseSnapshot> SnapshotAsync(IDatabaseConnection connection, string? schemaName = null, CancellationToken ct = default)
    {
        var effectiveSchema = await ResolveSchemaAsync(connection, schemaName, ct).ConfigureAwait(false);
        var tables = new List<TableSnapshot>();
        var views = new List<ViewSnapshot>();

        var tableRows = await connection.ExecuteQueryAsync(
            """
            SELECT TABLE_NAME, TABLE_TYPE
            FROM INFORMATION_SCHEMA.TABLES
            WHERE TABLE_SCHEMA = @schema
            ORDER BY TABLE_NAME
            """,
            [new SqlParameterValue("schema", effectiveSchema)],
            ct: ct).ConfigureAwait(false);

        var colRows = await connection.ExecuteQueryAsync(
            """
            SELECT TABLE_NAME, COLUMN_NAME, DATA_TYPE, IS_NULLABLE, COLUMN_DEFAULT,
                   ORDINAL_POSITION, CHARACTER_MAXIMUM_LENGTH, NUMERIC_PRECISION, NUMERIC_SCALE
            FROM INFORMATION_SCHEMA.COLUMNS
            WHERE TABLE_SCHEMA = @schema
            ORDER BY TABLE_NAME, ORDINAL_POSITION
            """,
            [new SqlParameterValue("schema", effectiveSchema)],
            ct: ct).ConfigureAwait(false);

        var pkRows = await connection.ExecuteQueryAsync(
            """
            SELECT tc.TABLE_NAME, tc.CONSTRAINT_NAME, kcu.COLUMN_NAME, kcu.ORDINAL_POSITION
            FROM INFORMATION_SCHEMA.TABLE_CONSTRAINTS tc
            JOIN INFORMATION_SCHEMA.KEY_COLUMN_USAGE kcu
              ON tc.CONSTRAINT_NAME = kcu.CONSTRAINT_NAME
             AND tc.TABLE_SCHEMA = kcu.TABLE_SCHEMA
             AND tc.TABLE_NAME = kcu.TABLE_NAME
            WHERE tc.TABLE_SCHEMA = @schema AND tc.CONSTRAINT_TYPE = 'PRIMARY KEY'
            ORDER BY tc.TABLE_NAME, kcu.ORDINAL_POSITION
            """,
            [new SqlParameterValue("schema", effectiveSchema)],
            ct: ct).ConfigureAwait(false);

        var uqRows = await connection.ExecuteQueryAsync(
            """
            SELECT tc.TABLE_NAME, tc.CONSTRAINT_NAME, kcu.COLUMN_NAME, kcu.ORDINAL_POSITION
            FROM INFORMATION_SCHEMA.TABLE_CONSTRAINTS tc
            JOIN INFORMATION_SCHEMA.KEY_COLUMN_USAGE kcu
              ON tc.CONSTRAINT_NAME = kcu.CONSTRAINT_NAME
             AND tc.TABLE_SCHEMA = kcu.TABLE_SCHEMA
             AND tc.TABLE_NAME = kcu.TABLE_NAME
            WHERE tc.TABLE_SCHEMA = @schema AND tc.CONSTRAINT_TYPE = 'UNIQUE'
            ORDER BY tc.TABLE_NAME, tc.CONSTRAINT_NAME, kcu.ORDINAL_POSITION
            """,
            [new SqlParameterValue("schema", effectiveSchema)],
            ct: ct).ConfigureAwait(false);

        var colsByTable = new Dictionary<string, List<ColumnSnapshot>>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < colRows.Rows.Count; i++)
        {
            var tbl = colRows.GetString(i, "TABLE_NAME") ?? string.Empty;
            var dt = colRows.GetString(i, "DATA_TYPE") ?? "VARCHAR";
            var charLen = colRows.GetValue(i, "CHARACTER_MAXIMUM_LENGTH");
            var numPrec = colRows.GetValue(i, "NUMERIC_PRECISION");
            var numScale = colRows.GetValue(i, "NUMERIC_SCALE");

            if ((dt.Equals("varchar", StringComparison.OrdinalIgnoreCase) || dt.Equals("char", StringComparison.OrdinalIgnoreCase) || dt.Equals("nvarchar", StringComparison.OrdinalIgnoreCase)) && charLen is not null)
            {
                dt = $"{dt.ToUpperInvariant()}({charLen})";
            }
            else if ((dt.Equals("decimal", StringComparison.OrdinalIgnoreCase) || dt.Equals("numeric", StringComparison.OrdinalIgnoreCase)) && numPrec is not null)
            {
                dt = numScale is not null ? $"{dt.ToUpperInvariant()}({numPrec},{numScale})" : $"{dt.ToUpperInvariant()}({numPrec})";
            }

            if (!colsByTable.TryGetValue(tbl, out var list))
            {
                list = [];
                colsByTable[tbl] = list;
            }

            list.Add(new ColumnSnapshot
            {
                Name = colRows.GetString(i, "COLUMN_NAME") ?? string.Empty,
                DataType = dt,
                Nullable = string.Equals(colRows.GetString(i, "IS_NULLABLE"), "YES", StringComparison.OrdinalIgnoreCase),
                DefaultValue = colRows.GetString(i, "COLUMN_DEFAULT"),
                OrdinalPosition = colRows.GetInt32(i, "ORDINAL_POSITION")
            });
        }

        var pkByTable = new Dictionary<string, (string Name, List<string> Cols)>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < pkRows.Rows.Count; i++)
        {
            var tbl = pkRows.GetString(i, "TABLE_NAME") ?? string.Empty;
            var name = pkRows.GetString(i, "CONSTRAINT_NAME") ?? $"PK_{tbl}";
            var col = pkRows.GetString(i, "COLUMN_NAME") ?? string.Empty;
            if (!pkByTable.TryGetValue(tbl, out var entry))
            {
                entry = (name, []);
                pkByTable[tbl] = entry;
            }

            entry.Cols.Add(col);
        }

        var uqByTable = new Dictionary<string, Dictionary<string, List<string>>>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < uqRows.Rows.Count; i++)
        {
            var tbl = uqRows.GetString(i, "TABLE_NAME") ?? string.Empty;
            var name = uqRows.GetString(i, "CONSTRAINT_NAME") ?? string.Empty;
            var col = uqRows.GetString(i, "COLUMN_NAME") ?? string.Empty;
            if (!uqByTable.TryGetValue(tbl, out var map))
            {
                map = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
                uqByTable[tbl] = map;
            }

            if (!map.TryGetValue(name, out var cols))
            {
                cols = [];
                map[name] = cols;
            }

            cols.Add(col);
        }

        for (var i = 0; i < tableRows.Rows.Count; i++)
        {
            var name = tableRows.GetString(i, "TABLE_NAME") ?? string.Empty;
            var type = tableRows.GetString(i, "TABLE_TYPE") ?? string.Empty;

            if (type.Contains("VIEW", StringComparison.OrdinalIgnoreCase))
            {
                views.Add(new ViewSnapshot { Name = name, SchemaName = effectiveSchema });
            }
            else
            {
                PrimaryKeySnapshot? pk = pkByTable.TryGetValue(name, out var pkInfo)
                    ? new PrimaryKeySnapshot { Name = pkInfo.Name, TableName = name, ColumnNames = pkInfo.Cols }
                    : null;

                var uqs = uqByTable.TryGetValue(name, out var uqm)
                    ? uqm.Select(kv => new UniqueConstraintSnapshot { Name = kv.Key, TableName = name, ColumnNames = kv.Value }).ToList()
                    : [];

                tables.Add(new TableSnapshot
                {
                    Name = name,
                    SchemaName = effectiveSchema,
                    Columns = colsByTable.GetValueOrDefault(name) ?? [],
                    PrimaryKey = pk,
                    UniqueConstraints = uqs
                });
            }
        }

        return new DatabaseSnapshot
        {
            DatabaseProductName = connection.DatabaseProductName ?? DialectName,
            DatabaseProductVersion = connection.DatabaseProductVersion ?? string.Empty,
            DialectName = DialectName,
            DefaultSchemaName = effectiveSchema,
            CapturedAtUtc = DateTimeOffset.UtcNow,
            Schemas =
            [
                new SchemaSnapshot
                {
                    Name = effectiveSchema,
                    Tables = tables,
                    Views = views,
                    Sequences = []
                }
            ]
        };
    }

    public async Task<bool> TableExistsAsync(IDatabaseConnection connection, string? schemaName, string tableName, CancellationToken ct = default)
    {
        var schema = await ResolveSchemaAsync(connection, schemaName, ct).ConfigureAwait(false);
        var count = await connection.ExecuteScalarAsync(
            "SELECT COUNT(*) FROM INFORMATION_SCHEMA.TABLES WHERE TABLE_SCHEMA = @schema AND LOWER(TABLE_NAME) = LOWER(@tbl) AND TABLE_TYPE = 'BASE TABLE'",
            [new("schema", schema), new("tbl", tableName)],
            ct: ct).ConfigureAwait(false);
        return Convert.ToInt64(count ?? 0L) > 0;
    }

    public async Task<bool> ColumnExistsAsync(IDatabaseConnection connection, string? schemaName, string tableName, string columnName, CancellationToken ct = default)
    {
        var schema = await ResolveSchemaAsync(connection, schemaName, ct).ConfigureAwait(false);
        var count = await connection.ExecuteScalarAsync(
            "SELECT COUNT(*) FROM INFORMATION_SCHEMA.COLUMNS WHERE TABLE_SCHEMA = @schema AND LOWER(TABLE_NAME) = LOWER(@tbl) AND LOWER(COLUMN_NAME) = LOWER(@col)",
            [new("schema", schema), new("tbl", tableName), new("col", columnName)],
            ct: ct).ConfigureAwait(false);
        return Convert.ToInt64(count ?? 0L) > 0;
    }

    public async Task<bool> IndexExistsAsync(IDatabaseConnection connection, string? schemaName, string? tableName, string? indexName, string? columnNames = null, CancellationToken ct = default)
    {
        var schema = await ResolveSchemaAsync(connection, schemaName, ct).ConfigureAwait(false);
        if (DialectName is "mysql" or "mariadb" && !string.IsNullOrWhiteSpace(indexName))
        {
            var sql = string.IsNullOrWhiteSpace(tableName)
                ? "SELECT COUNT(*) FROM INFORMATION_SCHEMA.STATISTICS WHERE TABLE_SCHEMA = @schema AND LOWER(INDEX_NAME) = LOWER(@idx)"
                : "SELECT COUNT(*) FROM INFORMATION_SCHEMA.STATISTICS WHERE TABLE_SCHEMA = @schema AND LOWER(TABLE_NAME) = LOWER(@tbl) AND LOWER(INDEX_NAME) = LOWER(@idx)";
            var parameters = string.IsNullOrWhiteSpace(tableName)
                ? new SqlParameterValue[] { new("schema", schema), new("idx", indexName) }
                : new SqlParameterValue[] { new("schema", schema), new("tbl", tableName), new("idx", indexName) };
            var count = await connection.ExecuteScalarAsync(sql, parameters, ct: ct).ConfigureAwait(false);
            return Convert.ToInt64(count ?? 0L) > 0;
        }

        return false;
    }

    public async Task<bool> ViewExistsAsync(IDatabaseConnection connection, string? schemaName, string viewName, CancellationToken ct = default)
    {
        var schema = await ResolveSchemaAsync(connection, schemaName, ct).ConfigureAwait(false);
        var count = await connection.ExecuteScalarAsync(
            "SELECT COUNT(*) FROM INFORMATION_SCHEMA.VIEWS WHERE TABLE_SCHEMA = @schema AND LOWER(TABLE_NAME) = LOWER(@v)",
            [new("schema", schema), new("v", viewName)],
            ct: ct).ConfigureAwait(false);
        return Convert.ToInt64(count ?? 0L) > 0;
    }

    public async Task<bool> ForeignKeyExistsAsync(IDatabaseConnection connection, string? schemaName, string? tableName, string foreignKeyName, CancellationToken ct = default)
    {
        var schema = await ResolveSchemaAsync(connection, schemaName, ct).ConfigureAwait(false);
        var count = await connection.ExecuteScalarAsync(
            "SELECT COUNT(*) FROM INFORMATION_SCHEMA.TABLE_CONSTRAINTS WHERE TABLE_SCHEMA = @schema AND CONSTRAINT_TYPE = 'FOREIGN KEY' AND LOWER(CONSTRAINT_NAME) = LOWER(@fk)",
            [new("schema", schema), new("fk", foreignKeyName)],
            ct: ct).ConfigureAwait(false);
        return Convert.ToInt64(count ?? 0L) > 0;
    }

    public async Task<bool> PrimaryKeyExistsAsync(IDatabaseConnection connection, string? schemaName, string? tableName, string? primaryKeyName = null, CancellationToken ct = default)
    {
        var schema = await ResolveSchemaAsync(connection, schemaName, ct).ConfigureAwait(false);
        if (!string.IsNullOrWhiteSpace(primaryKeyName))
        {
            var count = await connection.ExecuteScalarAsync(
                "SELECT COUNT(*) FROM INFORMATION_SCHEMA.TABLE_CONSTRAINTS WHERE TABLE_SCHEMA = @schema AND CONSTRAINT_TYPE = 'PRIMARY KEY' AND LOWER(CONSTRAINT_NAME) = LOWER(@pk)",
                [new("schema", schema), new("pk", primaryKeyName)],
                ct: ct).ConfigureAwait(false);
            return Convert.ToInt64(count ?? 0L) > 0;
        }

        if (!string.IsNullOrWhiteSpace(tableName))
        {
            var count = await connection.ExecuteScalarAsync(
                "SELECT COUNT(*) FROM INFORMATION_SCHEMA.TABLE_CONSTRAINTS WHERE TABLE_SCHEMA = @schema AND LOWER(TABLE_NAME) = LOWER(@tbl) AND CONSTRAINT_TYPE = 'PRIMARY KEY'",
                [new("schema", schema), new("tbl", tableName)],
                ct: ct).ConfigureAwait(false);
            return Convert.ToInt64(count ?? 0L) > 0;
        }

        return false;
    }

    public async Task<bool> UniqueConstraintExistsAsync(IDatabaseConnection connection, string? schemaName, string? tableName, string? constraintName, string? columnNames = null, CancellationToken ct = default)
    {
        var schema = await ResolveSchemaAsync(connection, schemaName, ct).ConfigureAwait(false);
        if (!string.IsNullOrWhiteSpace(constraintName))
        {
            var count = await connection.ExecuteScalarAsync(
                "SELECT COUNT(*) FROM INFORMATION_SCHEMA.TABLE_CONSTRAINTS WHERE TABLE_SCHEMA = @schema AND CONSTRAINT_TYPE = 'UNIQUE' AND LOWER(CONSTRAINT_NAME) = LOWER(@uq)",
                [new("schema", schema), new("uq", constraintName)],
                ct: ct).ConfigureAwait(false);
            return Convert.ToInt64(count ?? 0L) > 0;
        }

        return false;
    }

    public Task<bool> SequenceExistsAsync(IDatabaseConnection connection, string? schemaName, string sequenceName, CancellationToken ct = default) =>
        Task.FromResult(false);

    private async Task<string> ResolveSchemaAsync(IDatabaseConnection connection, string? schemaName, CancellationToken ct)
    {
        if (!string.IsNullOrWhiteSpace(schemaName))
        {
            return schemaName;
        }

        if (DialectName is "mysql" or "mariadb")
        {
            var db = await connection.ExecuteScalarAsync("SELECT DATABASE()", ct: ct).ConfigureAwait(false);
            return Convert.ToString(db) ?? string.Empty;
        }

        if (DialectName is "mssql" or "sybase")
        {
            return "dbo";
        }

        return "PUBLIC";
    }
}
