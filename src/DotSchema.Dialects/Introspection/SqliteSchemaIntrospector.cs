using System.Text.RegularExpressions;
using DotSchema.Core.Abstractions;
using DotSchema.Core.Snapshot;

namespace DotSchema.Dialects.Introspection;

public sealed class SqliteSchemaIntrospector : ISchemaIntrospector
{
    public string DialectName => "sqlite";

    public async Task<DatabaseSnapshot> SnapshotAsync(IDatabaseConnection connection, string? schemaName = null, CancellationToken ct = default)
    {
        var tables = new List<TableSnapshot>();
        var views = new List<ViewSnapshot>();

        var objects = await connection.ExecuteQueryAsync(
            "SELECT type, name, sql FROM sqlite_master WHERE type IN ('table', 'view') AND name NOT LIKE 'sqlite_%' ORDER BY name",
            ct: ct).ConfigureAwait(false);

        for (var i = 0; i < objects.Rows.Count; i++)
        {
            var type = objects.GetString(i, "type");
            var name = objects.GetString(i, "name");
            var ddl = objects.GetString(i, "sql");
            if (string.IsNullOrEmpty(name))
            {
                continue;
            }

            if (string.Equals(type, "view", StringComparison.OrdinalIgnoreCase))
            {
                views.Add(new ViewSnapshot
                {
                    Name = name,
                    SchemaName = "main",
                    Definition = StripCreateViewHeader(ddl)
                });
            }
            else if (string.Equals(type, "table", StringComparison.OrdinalIgnoreCase))
            {
                var table = await IntrospectTableAsync(connection, name, ddl, ct).ConfigureAwait(false);
                tables.Add(table);
            }
        }

        return new DatabaseSnapshot
        {
            DatabaseProductName = connection.DatabaseProductName ?? "SQLite",
            DatabaseProductVersion = connection.DatabaseProductVersion ?? string.Empty,
            DialectName = DialectName,
            DefaultSchemaName = "main",
            CapturedAtUtc = DateTimeOffset.UtcNow,
            Schemas =
            [
                new SchemaSnapshot
                {
                    Name = "main",
                    Tables = tables,
                    Views = views,
                    Sequences = []
                }
            ]
        };
    }

    private static async Task<TableSnapshot> IntrospectTableAsync(
        IDatabaseConnection connection,
        string tableName,
        string? ddl,
        CancellationToken ct)
    {
        var quotedTable = QuoteSqlite(tableName);
        var ddlHasAutoIncrement = ddl is not null && ddl.Contains("AUTOINCREMENT", StringComparison.OrdinalIgnoreCase);

        // Columns & PK
        var colInfo = await connection.ExecuteQueryAsync($"PRAGMA table_info({quotedTable})", ct: ct).ConfigureAwait(false);
        var columns = new List<ColumnSnapshot>(colInfo.Rows.Count);
        var pkParts = new List<(int Order, string Name)>();

        for (var i = 0; i < colInfo.Rows.Count; i++)
        {
            var colName = colInfo.GetString(i, "name") ?? string.Empty;
            var colType = colInfo.GetString(i, "type") ?? string.Empty;
            var notNull = colInfo.GetInt32(i, "notnull") != 0;
            var dflt = NormalizeDefaultValue(colInfo.GetString(i, "dflt_value"));
            var pkOrder = colInfo.GetInt32(i, "pk");
            var cid = colInfo.GetInt32(i, "cid");

            if (pkOrder > 0)
            {
                pkParts.Add((pkOrder, colName));
            }

            columns.Add(new ColumnSnapshot
            {
                Name = colName,
                DataType = string.IsNullOrWhiteSpace(colType) ? "TEXT" : colType,
                Nullable = !notNull && pkOrder == 0,
                DefaultValue = dflt,
                AutoIncrement = pkOrder > 0 && ddlHasAutoIncrement && colType.Equals("INTEGER", StringComparison.OrdinalIgnoreCase),
                OrdinalPosition = cid + 1
            });
        }

        PrimaryKeySnapshot? primaryKey = null;
        if (pkParts.Count > 0)
        {
            var pkCols = pkParts.OrderBy(p => p.Order).Select(p => p.Name).ToList();
            primaryKey = new PrimaryKeySnapshot
            {
                Name = ExtractConstraintName(ddl, "PRIMARY KEY") ?? $"PK_{tableName}",
                TableName = tableName,
                ColumnNames = pkCols
            };
        }

        // Foreign Keys
        var fkInfo = await connection.ExecuteQueryAsync($"PRAGMA foreign_key_list({quotedTable})", ct: ct).ConfigureAwait(false);
        var fkGroups = new Dictionary<int, List<(int Seq, string FromCol, string RefTable, string ToCol, string? OnDelete, string? OnUpdate)>>();
        for (var i = 0; i < fkInfo.Rows.Count; i++)
        {
            var id = fkInfo.GetInt32(i, "id");
            var seq = fkInfo.GetInt32(i, "seq");
            var fromCol = fkInfo.GetString(i, "from") ?? string.Empty;
            var refTable = fkInfo.GetString(i, "table") ?? string.Empty;
            var toCol = fkInfo.GetString(i, "to") ?? string.Empty;
            var onDelete = fkInfo.GetString(i, "on_delete");
            var onUpdate = fkInfo.GetString(i, "on_update");

            if (!fkGroups.TryGetValue(id, out var list))
            {
                list = [];
                fkGroups[id] = list;
            }

            list.Add((seq, fromCol, refTable, toCol, onDelete, onUpdate));
        }

        var foreignKeys = new List<ForeignKeySnapshot>(fkGroups.Count);
        foreach (var (_, parts) in fkGroups.OrderBy(kv => kv.Key))
        {
            var ordered = parts.OrderBy(p => p.Seq).ToList();
            var first = ordered[0];
            var baseCols = ordered.Select(p => p.FromCol).ToList();
            var refCols = ordered.Select(p => p.ToCol).ToList();
            var namedFromDdl = ExtractForeignKeyNameFromDdl(ddl, baseCols[0], first.RefTable);
            var fkName = namedFromDdl ?? $"fk_{tableName}_{string.Join('_', baseCols)}";

            foreignKeys.Add(new ForeignKeySnapshot
            {
                Name = fkName,
                BaseTableName = tableName,
                BaseColumnNames = baseCols,
                ReferencedTableSchema = "main",
                ReferencedTableName = first.RefTable,
                ReferencedColumnNames = refCols,
                OnDelete = NormalizeFkAction(first.OnDelete),
                OnUpdate = NormalizeFkAction(first.OnUpdate)
            });
        }

        // Indexes & Unique Constraints
        var idxList = await connection.ExecuteQueryAsync($"PRAGMA index_list({quotedTable})", ct: ct).ConfigureAwait(false);
        var indexes = new List<IndexSnapshot>();
        var uniqueConstraints = new List<UniqueConstraintSnapshot>();

        for (var i = 0; i < idxList.Rows.Count; i++)
        {
            var idxName = idxList.GetString(i, "name");
            if (string.IsNullOrEmpty(idxName))
            {
                continue;
            }

            var isUnique = idxList.GetInt32(i, "unique") != 0;
            var origin = idxList.GetString(i, "origin") ?? "c";

            if (origin.Equals("pk", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var idxColsQuery = await connection.ExecuteQueryAsync($"PRAGMA index_info({QuoteSqlite(idxName)})", ct: ct).ConfigureAwait(false);
            var cols = new List<(int SeqNo, string Name)>();
            for (var c = 0; c < idxColsQuery.Rows.Count; c++)
            {
                var seqNo = idxColsQuery.GetInt32(c, "seqno");
                var colName = idxColsQuery.GetString(c, "name");
                if (!string.IsNullOrEmpty(colName))
                {
                    cols.Add((seqNo, colName));
                }
            }

            var orderedCols = cols.OrderBy(c => c.SeqNo).Select(c => c.Name).ToList();

            if (origin.Equals("u", StringComparison.OrdinalIgnoreCase))
            {
                uniqueConstraints.Add(new UniqueConstraintSnapshot
                {
                    Name = idxName,
                    TableName = tableName,
                    ColumnNames = orderedCols
                });
            }
            else
            {
                indexes.Add(new IndexSnapshot
                {
                    Name = idxName,
                    TableName = tableName,
                    Unique = isUnique,
                    ColumnNames = orderedCols
                });
            }
        }

        // Check Constraints parsed from DDL
        var checkConstraints = ParseCheckConstraints(tableName, ddl);

        return new TableSnapshot
        {
            Name = tableName,
            SchemaName = "main",
            Columns = columns,
            PrimaryKey = primaryKey,
            ForeignKeys = foreignKeys,
            UniqueConstraints = uniqueConstraints,
            CheckConstraints = checkConstraints,
            Indexes = indexes
        };
    }

    public async Task<bool> TableExistsAsync(IDatabaseConnection connection, string? schemaName, string tableName, CancellationToken ct = default)
    {
        var count = await connection.ExecuteScalarAsync(
            "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND LOWER(name) = LOWER(@name)",
            [new("name", tableName)],
            ct: ct).ConfigureAwait(false);
        return Convert.ToInt64(count ?? 0L) > 0;
    }

    public async Task<bool> ColumnExistsAsync(IDatabaseConnection connection, string? schemaName, string tableName, string columnName, CancellationToken ct = default)
    {
        if (!await TableExistsAsync(connection, schemaName, tableName, ct).ConfigureAwait(false))
        {
            return false;
        }

        var result = await connection.ExecuteQueryAsync($"PRAGMA table_info({QuoteSqlite(tableName)})", ct: ct).ConfigureAwait(false);
        for (var i = 0; i < result.Rows.Count; i++)
        {
            if (string.Equals(result.GetString(i, "name"), columnName, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    public async Task<bool> IndexExistsAsync(IDatabaseConnection connection, string? schemaName, string? tableName, string? indexName, string? columnNames = null, CancellationToken ct = default)
    {
        if (!string.IsNullOrWhiteSpace(indexName))
        {
            var sql = string.IsNullOrWhiteSpace(tableName)
                ? "SELECT COUNT(*) FROM sqlite_master WHERE type = 'index' AND LOWER(name) = LOWER(@idx)"
                : "SELECT COUNT(*) FROM sqlite_master WHERE type = 'index' AND LOWER(name) = LOWER(@idx) AND LOWER(tbl_name) = LOWER(@tbl)";
            var parameters = string.IsNullOrWhiteSpace(tableName)
                ? [new Core.Sql.SqlParameterValue("idx", indexName)]
                : new Core.Sql.SqlParameterValue[] { new("idx", indexName), new("tbl", tableName) };
            var count = await connection.ExecuteScalarAsync(sql, parameters, ct: ct).ConfigureAwait(false);
            return Convert.ToInt64(count ?? 0L) > 0;
        }

        if (!string.IsNullOrWhiteSpace(tableName) && !string.IsNullOrWhiteSpace(columnNames))
        {
            var expected = columnNames.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            var idxList = await connection.ExecuteQueryAsync($"PRAGMA index_list({QuoteSqlite(tableName)})", ct: ct).ConfigureAwait(false);
            for (var i = 0; i < idxList.Rows.Count; i++)
            {
                var name = idxList.GetString(i, "name");
                if (string.IsNullOrEmpty(name))
                {
                    continue;
                }

                var info = await connection.ExecuteQueryAsync($"PRAGMA index_info({QuoteSqlite(name)})", ct: ct).ConfigureAwait(false);
                var cols = new List<(int Seq, string Name)>();
                for (var c = 0; c < info.Rows.Count; c++)
                {
                    cols.Add((info.GetInt32(c, "seqno"), info.GetString(c, "name") ?? string.Empty));
                }

                var ordered = cols.OrderBy(c => c.Seq).Select(c => c.Name).ToArray();
                if (ordered.Length == expected.Length && ordered.Zip(expected).All(p => p.First.Equals(p.Second, StringComparison.OrdinalIgnoreCase)))
                {
                    return true;
                }
            }
        }

        return false;
    }

    public async Task<bool> ViewExistsAsync(IDatabaseConnection connection, string? schemaName, string viewName, CancellationToken ct = default)
    {
        var count = await connection.ExecuteScalarAsync(
            "SELECT COUNT(*) FROM sqlite_master WHERE type = 'view' AND LOWER(name) = LOWER(@name)",
            [new("name", viewName)],
            ct: ct).ConfigureAwait(false);
        return Convert.ToInt64(count ?? 0L) > 0;
    }

    public async Task<bool> ForeignKeyExistsAsync(IDatabaseConnection connection, string? schemaName, string? tableName, string foreignKeyName, CancellationToken ct = default)
    {
        var snapshot = await SnapshotAsync(connection, schemaName, ct).ConfigureAwait(false);
        var tables = snapshot.Schemas.SelectMany(s => s.Tables);
        if (!string.IsNullOrWhiteSpace(tableName))
        {
            tables = tables.Where(t => t.Name.Equals(tableName, StringComparison.OrdinalIgnoreCase));
        }

        return tables.SelectMany(t => t.ForeignKeys)
            .Any(fk => fk.Name.Equals(foreignKeyName, StringComparison.OrdinalIgnoreCase));
    }

    public async Task<bool> PrimaryKeyExistsAsync(IDatabaseConnection connection, string? schemaName, string? tableName, string? primaryKeyName = null, CancellationToken ct = default)
    {
        var snapshot = await SnapshotAsync(connection, schemaName, ct).ConfigureAwait(false);
        var tables = snapshot.Schemas.SelectMany(s => s.Tables);
        if (!string.IsNullOrWhiteSpace(tableName))
        {
            tables = tables.Where(t => t.Name.Equals(tableName, StringComparison.OrdinalIgnoreCase));
        }

        foreach (var t in tables)
        {
            if (t.PrimaryKey is null)
            {
                continue;
            }

            if (string.IsNullOrWhiteSpace(primaryKeyName) ||
                string.Equals(t.PrimaryKey.Name, primaryKeyName, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    public async Task<bool> UniqueConstraintExistsAsync(IDatabaseConnection connection, string? schemaName, string? tableName, string? constraintName, string? columnNames = null, CancellationToken ct = default)
    {
        var snapshot = await SnapshotAsync(connection, schemaName, ct).ConfigureAwait(false);
        var tables = snapshot.Schemas.SelectMany(s => s.Tables);
        if (!string.IsNullOrWhiteSpace(tableName))
        {
            tables = tables.Where(t => t.Name.Equals(tableName, StringComparison.OrdinalIgnoreCase));
        }

        var expectedCols = string.IsNullOrWhiteSpace(columnNames)
            ? null
            : columnNames.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        foreach (var uq in tables.SelectMany(t => t.UniqueConstraints))
        {
            if (!string.IsNullOrWhiteSpace(constraintName) && uq.Name.Equals(constraintName, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            if (expectedCols is not null &&
                uq.ColumnNames.Count == expectedCols.Length &&
                uq.ColumnNames.Zip(expectedCols).All(p => p.First.Equals(p.Second, StringComparison.OrdinalIgnoreCase)))
            {
                return true;
            }
        }

        return false;
    }

    public Task<bool> SequenceExistsAsync(IDatabaseConnection connection, string? schemaName, string sequenceName, CancellationToken ct = default) =>
        Task.FromResult(false);

    internal static string? NormalizeDefaultValue(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        var trimmed = raw.Trim();
        if (trimmed.Equals("NULL", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        if (trimmed.Length >= 2 && trimmed[0] == '\'' && trimmed[^1] == '\'')
        {
            // Verify it is a single SQL string literal (opening quote closes at the final char).
            var i = 1;
            while (i < trimmed.Length - 1)
            {
                if (trimmed[i] == '\'')
                {
                    if (i + 1 < trimmed.Length - 1 && trimmed[i + 1] == '\'')
                    {
                        i += 2;
                        continue;
                    }

                    // Closed early (e.g. 'a' || 'b'); keep original expression.
                    return trimmed;
                }

                i++;
            }

            return trimmed[1..^1].Replace("''", "'", StringComparison.Ordinal);
        }

        return trimmed;
    }

    internal static string? StripCreateViewHeader(string? ddl)
    {
        if (string.IsNullOrWhiteSpace(ddl))
        {
            return ddl;
        }

        var m = Regex.Match(
            ddl,
            @"^\s*CREATE\s+(?:TEMP(?:ORARY)?\s+)?VIEW\s+(?:IF\s+NOT\s+EXISTS\s+)?(?:(?:""(?:""""|[^""])*""|`(?:``|[^`])*`|\[[^\]]+\]|[A-Za-z0-9_]+)\s*\.\s*)?(?:""(?:""""|[^""])*""|`(?:``|[^`])*`|\[[^\]]+\]|[A-Za-z0-9_]+)(?:\s*\([^)]*\))?\s+AS\s+",
            RegexOptions.IgnoreCase | RegexOptions.Singleline,
            TimeSpan.FromSeconds(1));

        var body = m.Success ? ddl[m.Length..] : ddl;
        return body.Trim().TrimEnd(';').Trim();
    }

    private static string QuoteSqlite(string name) =>
        $"\"{name.Replace("\"", "\"\"", StringComparison.Ordinal)}\"";

    private static string? NormalizeFkAction(string? action) =>
        string.IsNullOrWhiteSpace(action) || action.Equals("NO ACTION", StringComparison.OrdinalIgnoreCase)
            ? null
            : action.ToUpperInvariant();

    private static string? ExtractConstraintName(string? ddl, string keyword)
    {
        if (string.IsNullOrWhiteSpace(ddl))
        {
            return null;
        }

        var m = Regex.Match(ddl, $@"CONSTRAINT\s+[""`\[\]]?([A-Za-z0-9_]+)[""`\[\]]?\s+{Regex.Escape(keyword)}", RegexOptions.IgnoreCase, TimeSpan.FromSeconds(1));
        return m.Success ? m.Groups[1].Value : null;
    }

    private static string? ExtractForeignKeyNameFromDdl(string? ddl, string firstColumn, string refTable)
    {
        if (string.IsNullOrWhiteSpace(ddl))
        {
            return null;
        }

        var pattern = $@"CONSTRAINT\s+[""`\[\]]?([A-Za-z0-9_]+)[""`\[\]]?\s+FOREIGN\s+KEY\s*\([^)]*\b{Regex.Escape(firstColumn)}\b[^)]*\)\s*REFERENCES\s+[""`\[\]]?{Regex.Escape(refTable)}[""`\[\]]?";
        var m = Regex.Match(ddl, pattern, RegexOptions.IgnoreCase, TimeSpan.FromSeconds(1));
        return m.Success ? m.Groups[1].Value : null;
    }

    internal static List<CheckConstraintSnapshot> ParseCheckConstraints(string tableName, string? ddl)
    {
        var results = new List<CheckConstraintSnapshot>();
        if (string.IsNullOrWhiteSpace(ddl))
        {
            return results;
        }

        var idx = 0;
        var counter = 1;
        while (idx < ddl.Length)
        {
            var m = Regex.Match(ddl[idx..], @"(?:CONSTRAINT\s+[""`\[\]]?([A-Za-z0-9_]+)[""`\[\]]?\s+)?\bCHECK\s*\(", RegexOptions.IgnoreCase, TimeSpan.FromSeconds(1));
            if (!m.Success)
            {
                break;
            }

            var constraintName = m.Groups[1].Success ? m.Groups[1].Value : $"chk_{tableName}_{counter++}";
            var openParen = idx + m.Index + m.Length - 1;
            var closeParen = FindMatchingParen(ddl, openParen);
            if (closeParen < 0)
            {
                break;
            }

            var expr = ddl[(openParen + 1)..closeParen].Trim();
            results.Add(new CheckConstraintSnapshot
            {
                Name = constraintName,
                TableName = tableName,
                Expression = expr
            });

            idx = closeParen + 1;
        }

        return results;
    }

    private static int FindMatchingParen(string text, int openIndex)
    {
        var depth = 0;
        var inSingle = false;
        var inDouble = false;

        for (var i = openIndex; i < text.Length; i++)
        {
            var c = text[i];
            if (inSingle)
            {
                if (c == '\'')
                {
                    if (i + 1 < text.Length && text[i + 1] == '\'')
                    {
                        i++;
                    }
                    else
                    {
                        inSingle = false;
                    }
                }

                continue;
            }

            if (inDouble)
            {
                if (c == '"')
                {
                    if (i + 1 < text.Length && text[i + 1] == '"')
                    {
                        i++;
                    }
                    else
                    {
                        inDouble = false;
                    }
                }

                continue;
            }

            if (c == '\'')
            {
                inSingle = true;
            }
            else if (c == '"')
            {
                inDouble = true;
            }
            else if (c == '(')
            {
                depth++;
            }
            else if (c == ')')
            {
                depth--;
                if (depth == 0)
                {
                    return i;
                }
            }
        }

        return -1;
    }
}
