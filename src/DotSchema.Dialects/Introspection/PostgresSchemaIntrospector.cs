using DotSchema.Core.Abstractions;
using DotSchema.Core.Snapshot;
using DotSchema.Core.Sql;

namespace DotSchema.Dialects.Introspection;

public sealed class PostgresSchemaIntrospector(string dialectName = "postgresql") : ISchemaIntrospector
{
    public string DialectName => dialectName;

    public async Task<DatabaseSnapshot> SnapshotAsync(IDatabaseConnection connection, string? schemaName = null, CancellationToken ct = default)
    {
        var targetSchema = string.IsNullOrWhiteSpace(schemaName) ? "public" : schemaName;

        var tables = await LoadTablesAsync(connection, targetSchema, ct).ConfigureAwait(false);
        var views = await LoadViewsAsync(connection, targetSchema, ct).ConfigureAwait(false);
        var sequences = await LoadSequencesAsync(connection, targetSchema, ct).ConfigureAwait(false);

        return new DatabaseSnapshot
        {
            DatabaseProductName = connection.DatabaseProductName ?? "PostgreSQL",
            DatabaseProductVersion = connection.DatabaseProductVersion ?? string.Empty,
            DialectName = DialectName,
            DefaultSchemaName = targetSchema,
            CapturedAtUtc = DateTimeOffset.UtcNow,
            Schemas =
            [
                new SchemaSnapshot
                {
                    Name = targetSchema,
                    Tables = tables,
                    Views = views,
                    Sequences = sequences
                }
            ]
        };
    }

    private static async Task<List<TableSnapshot>> LoadTablesAsync(IDatabaseConnection connection, string schema, CancellationToken ct)
    {
        var tableQuery = await connection.ExecuteQueryAsync(
            """
            SELECT c.relname AS table_name, obj_description(c.oid, 'pg_class') AS remarks
            FROM pg_catalog.pg_class c
            JOIN pg_catalog.pg_namespace n ON n.oid = c.relnamespace
            WHERE n.nspname = @schema AND c.relkind IN ('r', 'p')
            ORDER BY c.relname
            """,
            [new SqlParameterValue("schema", schema)],
            ct: ct).ConfigureAwait(false);

        var colQuery = await connection.ExecuteQueryAsync(
            """
            SELECT table_name, column_name, data_type, is_nullable, column_default,
                   is_identity, ordinal_position,
                   character_maximum_length, numeric_precision, numeric_scale
            FROM information_schema.columns
            WHERE table_schema = @schema
            ORDER BY table_name, ordinal_position
            """,
            [new SqlParameterValue("schema", schema)],
            ct: ct).ConfigureAwait(false);

        var pkQuery = await connection.ExecuteQueryAsync(
            """
            SELECT tc.table_name, tc.constraint_name, kcu.column_name, kcu.ordinal_position
            FROM information_schema.table_constraints tc
            JOIN information_schema.key_column_usage kcu
              ON tc.constraint_name = kcu.constraint_name AND tc.table_schema = kcu.table_schema
            WHERE tc.table_schema = @schema AND tc.constraint_type = 'PRIMARY KEY'
            ORDER BY tc.table_name, kcu.ordinal_position
            """,
            [new SqlParameterValue("schema", schema)],
            ct: ct).ConfigureAwait(false);

        var fkQuery = await connection.ExecuteQueryAsync(
            """
            SELECT tc.table_name, tc.constraint_name, kcu.column_name,
                   ccu.table_schema AS ref_schema, ccu.table_name AS ref_table, ccu.column_name AS ref_column,
                   rc.delete_rule, rc.update_rule, kcu.ordinal_position
            FROM information_schema.table_constraints tc
            JOIN information_schema.key_column_usage kcu
              ON tc.constraint_name = kcu.constraint_name AND tc.table_schema = kcu.table_schema
            JOIN information_schema.constraint_column_usage ccu
              ON ccu.constraint_name = tc.constraint_name AND ccu.table_schema = tc.table_schema
            JOIN information_schema.referential_constraints rc
              ON rc.constraint_name = tc.constraint_name AND rc.constraint_schema = tc.table_schema
            WHERE tc.table_schema = @schema AND tc.constraint_type = 'FOREIGN KEY'
            ORDER BY tc.table_name, tc.constraint_name, kcu.ordinal_position
            """,
            [new SqlParameterValue("schema", schema)],
            ct: ct).ConfigureAwait(false);

        var uqQuery = await connection.ExecuteQueryAsync(
            """
            SELECT tc.table_name, tc.constraint_name, kcu.column_name, kcu.ordinal_position
            FROM information_schema.table_constraints tc
            JOIN information_schema.key_column_usage kcu
              ON tc.constraint_name = kcu.constraint_name AND tc.table_schema = kcu.table_schema
            WHERE tc.table_schema = @schema AND tc.constraint_type = 'UNIQUE'
            ORDER BY tc.table_name, tc.constraint_name, kcu.ordinal_position
            """,
            [new SqlParameterValue("schema", schema)],
            ct: ct).ConfigureAwait(false);

        var checkQuery = await connection.ExecuteQueryAsync(
            """
            SELECT cl.relname AS table_name, con.conname AS constraint_name,
                   pg_get_constraintdef(con.oid) AS definition
            FROM pg_catalog.pg_constraint con
            JOIN pg_catalog.pg_class cl ON cl.oid = con.conrelid
            JOIN pg_catalog.pg_namespace n ON n.oid = cl.relnamespace
            WHERE n.nspname = @schema AND con.contype = 'c'
            ORDER BY cl.relname, con.conname
            """,
            [new SqlParameterValue("schema", schema)],
            ct: ct).ConfigureAwait(false);

        var idxQuery = await connection.ExecuteQueryAsync(
            """
            SELECT t.relname AS table_name, i.relname AS index_name, ix.indisunique AS is_unique,
                   a.attname AS column_name, array_position(ix.indkey, a.attnum) AS ord
            FROM pg_catalog.pg_index ix
            JOIN pg_catalog.pg_class t ON t.oid = ix.indrelid
            JOIN pg_catalog.pg_class i ON i.oid = ix.indexrelid
            JOIN pg_catalog.pg_namespace n ON n.oid = t.relnamespace
            JOIN pg_catalog.pg_attribute a ON a.attrelid = t.oid AND a.attnum = ANY(ix.indkey)
            WHERE n.nspname = @schema AND NOT ix.indisprimary
            ORDER BY t.relname, i.relname, ord
            """,
            [new SqlParameterValue("schema", schema)],
            ct: ct).ConfigureAwait(false);

        var colsByTable = new Dictionary<string, List<ColumnSnapshot>>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < colQuery.Rows.Count; i++)
        {
            var tbl = colQuery.GetString(i, "table_name") ?? string.Empty;
            var dflt = colQuery.GetString(i, "column_default");
            var isId = string.Equals(colQuery.GetString(i, "is_identity"), "YES", StringComparison.OrdinalIgnoreCase);
            var isSerial = dflt is not null && dflt.StartsWith("nextval(", StringComparison.OrdinalIgnoreCase);

            var dataType = FormatPgDataType(
                colQuery.GetString(i, "data_type") ?? "text",
                colQuery.GetValue(i, "character_maximum_length"),
                colQuery.GetValue(i, "numeric_precision"),
                colQuery.GetValue(i, "numeric_scale"));

            AddToList(colsByTable, tbl, new ColumnSnapshot
            {
                Name = colQuery.GetString(i, "column_name") ?? string.Empty,
                DataType = dataType,
                Nullable = string.Equals(colQuery.GetString(i, "is_nullable"), "YES", StringComparison.OrdinalIgnoreCase),
                DefaultValue = dflt,
                AutoIncrement = isId || isSerial,
                OrdinalPosition = colQuery.GetInt32(i, "ordinal_position")
            });
        }

        var pkByTable = new Dictionary<string, (string Name, List<string> Cols)>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < pkQuery.Rows.Count; i++)
        {
            var tbl = pkQuery.GetString(i, "table_name") ?? string.Empty;
            var name = pkQuery.GetString(i, "constraint_name") ?? $"pk_{tbl}";
            var col = pkQuery.GetString(i, "column_name") ?? string.Empty;
            if (!pkByTable.TryGetValue(tbl, out var entry))
            {
                entry = (name, []);
                pkByTable[tbl] = entry;
            }

            entry.Cols.Add(col);
        }

        var fkByTable = new Dictionary<string, Dictionary<string, (string RefSchema, string RefTable, string? OnDel, string? OnUpd, List<string> BaseCols, List<string> RefCols)>>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < fkQuery.Rows.Count; i++)
        {
            var tbl = fkQuery.GetString(i, "table_name") ?? string.Empty;
            var name = fkQuery.GetString(i, "constraint_name") ?? string.Empty;
            if (!fkByTable.TryGetValue(tbl, out var map))
            {
                map = new Dictionary<string, (string, string, string?, string?, List<string>, List<string>)>(StringComparer.OrdinalIgnoreCase);
                fkByTable[tbl] = map;
            }

            if (!map.TryGetValue(name, out var entry))
            {
                entry = (
                    fkQuery.GetString(i, "ref_schema") ?? schema,
                    fkQuery.GetString(i, "ref_table") ?? string.Empty,
                    NormalizeRule(fkQuery.GetString(i, "delete_rule")),
                    NormalizeRule(fkQuery.GetString(i, "update_rule")),
                    [],
                    []);
                map[name] = entry;
            }

            entry.BaseCols.Add(fkQuery.GetString(i, "column_name") ?? string.Empty);
            entry.RefCols.Add(fkQuery.GetString(i, "ref_column") ?? string.Empty);
        }

        var uqByTable = new Dictionary<string, Dictionary<string, List<string>>>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < uqQuery.Rows.Count; i++)
        {
            var tbl = uqQuery.GetString(i, "table_name") ?? string.Empty;
            var name = uqQuery.GetString(i, "constraint_name") ?? string.Empty;
            var col = uqQuery.GetString(i, "column_name") ?? string.Empty;
            AddToNestedList(uqByTable, tbl, name, col);
        }

        var chkByTable = new Dictionary<string, List<CheckConstraintSnapshot>>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < checkQuery.Rows.Count; i++)
        {
            var tbl = checkQuery.GetString(i, "table_name") ?? string.Empty;
            var name = checkQuery.GetString(i, "constraint_name") ?? string.Empty;
            var def = checkQuery.GetString(i, "definition") ?? string.Empty;
            if (def.StartsWith("CHECK ", StringComparison.OrdinalIgnoreCase))
            {
                def = def["CHECK ".Length..].Trim();
            }

            AddToList(chkByTable, tbl, new CheckConstraintSnapshot { Name = name, TableName = tbl, Expression = def });
        }

        var idxByTable = new Dictionary<string, Dictionary<string, (bool Unique, List<string> Cols)>>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < idxQuery.Rows.Count; i++)
        {
            var tbl = idxQuery.GetString(i, "table_name") ?? string.Empty;
            var name = idxQuery.GetString(i, "index_name") ?? string.Empty;
            var unique = idxQuery.GetBoolean(i, "is_unique");
            var col = idxQuery.GetString(i, "column_name") ?? string.Empty;
            if (!idxByTable.TryGetValue(tbl, out var map))
            {
                map = new Dictionary<string, (bool, List<string>)>(StringComparer.OrdinalIgnoreCase);
                idxByTable[tbl] = map;
            }

            if (!map.TryGetValue(name, out var entry))
            {
                entry = (unique, []);
                map[name] = entry;
            }

            entry.Cols.Add(col);
        }

        var tables = new List<TableSnapshot>(tableQuery.Rows.Count);
        for (var i = 0; i < tableQuery.Rows.Count; i++)
        {
            var tbl = tableQuery.GetString(i, "table_name") ?? string.Empty;
            var remarks = tableQuery.GetString(i, "remarks");
            PrimaryKeySnapshot? pk = pkByTable.TryGetValue(tbl, out var pkInfo)
                ? new PrimaryKeySnapshot { Name = pkInfo.Name, TableName = tbl, ColumnNames = pkInfo.Cols }
                : null;

            var fks = fkByTable.TryGetValue(tbl, out var fkm)
                ? fkm.Select(kv => new ForeignKeySnapshot
                {
                    Name = kv.Key,
                    BaseTableName = tbl,
                    BaseColumnNames = kv.Value.BaseCols,
                    ReferencedTableSchema = kv.Value.RefSchema,
                    ReferencedTableName = kv.Value.RefTable,
                    ReferencedColumnNames = kv.Value.RefCols,
                    OnDelete = kv.Value.OnDel,
                    OnUpdate = kv.Value.OnUpd
                }).ToList()
                : [];

            var uqs = uqByTable.TryGetValue(tbl, out var uqm)
                ? uqm.Select(kv => new UniqueConstraintSnapshot { Name = kv.Key, TableName = tbl, ColumnNames = kv.Value }).ToList()
                : [];

            var idxs = idxByTable.TryGetValue(tbl, out var idxm)
                ? idxm.Select(kv => new IndexSnapshot { Name = kv.Key, TableName = tbl, Unique = kv.Value.Unique, ColumnNames = kv.Value.Cols }).ToList()
                : [];

            tables.Add(new TableSnapshot
            {
                Name = tbl,
                SchemaName = schema,
                Remarks = remarks,
                Columns = colsByTable.GetValueOrDefault(tbl) ?? [],
                PrimaryKey = pk,
                ForeignKeys = fks,
                UniqueConstraints = uqs,
                CheckConstraints = chkByTable.GetValueOrDefault(tbl) ?? [],
                Indexes = idxs
            });
        }

        return tables;
    }

    private static async Task<List<ViewSnapshot>> LoadViewsAsync(IDatabaseConnection connection, string schema, CancellationToken ct)
    {
        var query = await connection.ExecuteQueryAsync(
            """
            SELECT c.relname AS view_name, pg_get_viewdef(c.oid, true) AS definition,
                   obj_description(c.oid, 'pg_class') AS remarks
            FROM pg_catalog.pg_class c
            JOIN pg_catalog.pg_namespace n ON n.oid = c.relnamespace
            WHERE n.nspname = @schema AND c.relkind = 'v'
            ORDER BY c.relname
            """,
            [new SqlParameterValue("schema", schema)],
            ct: ct).ConfigureAwait(false);

        var views = new List<ViewSnapshot>(query.Rows.Count);
        for (var i = 0; i < query.Rows.Count; i++)
        {
            views.Add(new ViewSnapshot
            {
                Name = query.GetString(i, "view_name") ?? string.Empty,
                SchemaName = schema,
                Definition = query.GetString(i, "definition"),
                Remarks = query.GetString(i, "remarks")
            });
        }

        return views;
    }

    private static async Task<List<SequenceSnapshot>> LoadSequencesAsync(IDatabaseConnection connection, string schema, CancellationToken ct)
    {
        var query = await connection.ExecuteQueryAsync(
            """
            SELECT sequencename, start_value, increment_by, min_value, max_value, cycle, cache_size
            FROM pg_catalog.pg_sequences
            WHERE schemaname = @schema
            ORDER BY sequencename
            """,
            [new SqlParameterValue("schema", schema)],
            ct: ct).ConfigureAwait(false);

        var sequences = new List<SequenceSnapshot>(query.Rows.Count);
        for (var i = 0; i < query.Rows.Count; i++)
        {
            sequences.Add(new SequenceSnapshot
            {
                Name = query.GetString(i, "sequencename") ?? string.Empty,
                SchemaName = schema,
                StartValue = query.GetInt64(i, "start_value"),
                IncrementBy = query.GetInt64(i, "increment_by"),
                MinValue = query.GetInt64(i, "min_value"),
                MaxValue = query.GetInt64(i, "max_value"),
                Cycle = query.GetBoolean(i, "cycle"),
                CacheSize = query.GetInt64(i, "cache_size")
            });
        }

        return sequences;
    }

    public async Task<bool> TableExistsAsync(IDatabaseConnection connection, string? schemaName, string tableName, CancellationToken ct = default)
    {
        var schema = string.IsNullOrWhiteSpace(schemaName) ? "public" : schemaName;
        var count = await connection.ExecuteScalarAsync(
            "SELECT COUNT(*) FROM information_schema.tables WHERE table_schema = @schema AND LOWER(table_name) = LOWER(@tbl) AND table_type = 'BASE TABLE'",
            [new("schema", schema), new("tbl", tableName)],
            ct: ct).ConfigureAwait(false);
        return Convert.ToInt64(count ?? 0L) > 0;
    }

    public async Task<bool> ColumnExistsAsync(IDatabaseConnection connection, string? schemaName, string tableName, string columnName, CancellationToken ct = default)
    {
        var schema = string.IsNullOrWhiteSpace(schemaName) ? "public" : schemaName;
        var count = await connection.ExecuteScalarAsync(
            "SELECT COUNT(*) FROM information_schema.columns WHERE table_schema = @schema AND LOWER(table_name) = LOWER(@tbl) AND LOWER(column_name) = LOWER(@col)",
            [new("schema", schema), new("tbl", tableName), new("col", columnName)],
            ct: ct).ConfigureAwait(false);
        return Convert.ToInt64(count ?? 0L) > 0;
    }

    public async Task<bool> IndexExistsAsync(IDatabaseConnection connection, string? schemaName, string? tableName, string? indexName, string? columnNames = null, CancellationToken ct = default)
    {
        var schema = string.IsNullOrWhiteSpace(schemaName) ? "public" : schemaName;
        if (!string.IsNullOrWhiteSpace(indexName))
        {
            var count = await connection.ExecuteScalarAsync(
                "SELECT COUNT(*) FROM pg_catalog.pg_indexes WHERE schemaname = @schema AND LOWER(indexname) = LOWER(@idx)",
                [new("schema", schema), new("idx", indexName)],
                ct: ct).ConfigureAwait(false);
            return Convert.ToInt64(count ?? 0L) > 0;
        }

        if (!string.IsNullOrWhiteSpace(tableName) && !string.IsNullOrWhiteSpace(columnNames))
        {
            var snapshot = await SnapshotAsync(connection, schema, ct).ConfigureAwait(false);
            var expected = columnNames.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            return snapshot.Schemas.SelectMany(s => s.Tables)
                .Where(t => t.Name.Equals(tableName, StringComparison.OrdinalIgnoreCase))
                .SelectMany(t => t.Indexes)
                .Any(idx => idx.ColumnNames.Count == expected.Length && idx.ColumnNames.Zip(expected).All(p => p.First.Equals(p.Second, StringComparison.OrdinalIgnoreCase)));
        }

        return false;
    }

    public async Task<bool> ViewExistsAsync(IDatabaseConnection connection, string? schemaName, string viewName, CancellationToken ct = default)
    {
        var schema = string.IsNullOrWhiteSpace(schemaName) ? "public" : schemaName;
        var count = await connection.ExecuteScalarAsync(
            "SELECT COUNT(*) FROM information_schema.views WHERE table_schema = @schema AND LOWER(table_name) = LOWER(@v)",
            [new("schema", schema), new("v", viewName)],
            ct: ct).ConfigureAwait(false);
        return Convert.ToInt64(count ?? 0L) > 0;
    }

    public async Task<bool> ForeignKeyExistsAsync(IDatabaseConnection connection, string? schemaName, string? tableName, string foreignKeyName, CancellationToken ct = default)
    {
        var schema = string.IsNullOrWhiteSpace(schemaName) ? "public" : schemaName;
        var count = await connection.ExecuteScalarAsync(
            "SELECT COUNT(*) FROM information_schema.table_constraints WHERE table_schema = @schema AND constraint_type = 'FOREIGN KEY' AND LOWER(constraint_name) = LOWER(@fk)",
            [new("schema", schema), new("fk", foreignKeyName)],
            ct: ct).ConfigureAwait(false);
        return Convert.ToInt64(count ?? 0L) > 0;
    }

    public async Task<bool> PrimaryKeyExistsAsync(IDatabaseConnection connection, string? schemaName, string? tableName, string? primaryKeyName = null, CancellationToken ct = default)
    {
        var schema = string.IsNullOrWhiteSpace(schemaName) ? "public" : schemaName;
        if (!string.IsNullOrWhiteSpace(primaryKeyName))
        {
            var count = await connection.ExecuteScalarAsync(
                "SELECT COUNT(*) FROM information_schema.table_constraints WHERE table_schema = @schema AND constraint_type = 'PRIMARY KEY' AND LOWER(constraint_name) = LOWER(@pk)",
                [new("schema", schema), new("pk", primaryKeyName)],
                ct: ct).ConfigureAwait(false);
            return Convert.ToInt64(count ?? 0L) > 0;
        }

        if (!string.IsNullOrWhiteSpace(tableName))
        {
            var count = await connection.ExecuteScalarAsync(
                "SELECT COUNT(*) FROM information_schema.table_constraints WHERE table_schema = @schema AND LOWER(table_name) = LOWER(@tbl) AND constraint_type = 'PRIMARY KEY'",
                [new("schema", schema), new("tbl", tableName)],
                ct: ct).ConfigureAwait(false);
            return Convert.ToInt64(count ?? 0L) > 0;
        }

        return false;
    }

    public async Task<bool> UniqueConstraintExistsAsync(IDatabaseConnection connection, string? schemaName, string? tableName, string? constraintName, string? columnNames = null, CancellationToken ct = default)
    {
        var schema = string.IsNullOrWhiteSpace(schemaName) ? "public" : schemaName;
        if (!string.IsNullOrWhiteSpace(constraintName))
        {
            var count = await connection.ExecuteScalarAsync(
                "SELECT COUNT(*) FROM information_schema.table_constraints WHERE table_schema = @schema AND constraint_type = 'UNIQUE' AND LOWER(constraint_name) = LOWER(@uq)",
                [new("schema", schema), new("uq", constraintName)],
                ct: ct).ConfigureAwait(false);
            return Convert.ToInt64(count ?? 0L) > 0;
        }

        if (!string.IsNullOrWhiteSpace(tableName) && !string.IsNullOrWhiteSpace(columnNames))
        {
            var snapshot = await SnapshotAsync(connection, schema, ct).ConfigureAwait(false);
            var expected = columnNames.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            return snapshot.Schemas.SelectMany(s => s.Tables)
                .Where(t => t.Name.Equals(tableName, StringComparison.OrdinalIgnoreCase))
                .SelectMany(t => t.UniqueConstraints)
                .Any(uq => uq.ColumnNames.Count == expected.Length && uq.ColumnNames.Zip(expected).All(p => p.First.Equals(p.Second, StringComparison.OrdinalIgnoreCase)));
        }

        return false;
    }

    public async Task<bool> SequenceExistsAsync(IDatabaseConnection connection, string? schemaName, string sequenceName, CancellationToken ct = default)
    {
        var schema = string.IsNullOrWhiteSpace(schemaName) ? "public" : schemaName;
        var count = await connection.ExecuteScalarAsync(
            "SELECT COUNT(*) FROM information_schema.sequences WHERE sequence_schema = @schema AND LOWER(sequence_name) = LOWER(@seq)",
            [new("schema", schema), new("seq", sequenceName)],
            ct: ct).ConfigureAwait(false);
        return Convert.ToInt64(count ?? 0L) > 0;
    }

    private static string FormatPgDataType(string dataType, object? charLen, object? numPrec, object? numScale)
    {
        var lower = dataType.ToLowerInvariant();
        if ((lower is "character varying" or "character") && charLen is not null)
        {
            return $"{(lower == "character" ? "CHAR" : "VARCHAR")}({charLen})";
        }

        if (lower is "numeric" && numPrec is not null)
        {
            return numScale is not null ? $"NUMERIC({numPrec},{numScale})" : $"NUMERIC({numPrec})";
        }

        return dataType;
    }

    private static string? NormalizeRule(string? rule) =>
        string.IsNullOrWhiteSpace(rule) || rule.Equals("NO ACTION", StringComparison.OrdinalIgnoreCase)
            ? null
            : rule.ToUpperInvariant();

    private static void AddToList<T>(Dictionary<string, List<T>> dict, string key, T item)
    {
        if (!dict.TryGetValue(key, out var list))
        {
            list = [];
            dict[key] = list;
        }

        list.Add(item);
    }

    private static void AddToNestedList(Dictionary<string, Dictionary<string, List<string>>> dict, string outer, string inner, string item)
    {
        if (!dict.TryGetValue(outer, out var innerMap))
        {
            innerMap = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            dict[outer] = innerMap;
        }

        AddToList(innerMap, inner, item);
    }
}
