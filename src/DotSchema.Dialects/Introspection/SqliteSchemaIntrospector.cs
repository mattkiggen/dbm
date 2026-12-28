using System.Globalization;
using System.Text.RegularExpressions;
using DotSchema.Core.Abstractions;
using DotSchema.Core.Snapshot;

namespace DotSchema.Dialects.Introspection;

public sealed partial class SqliteSchemaIntrospector : ISchemaIntrospector
{
    public string DialectName => "sqlite";

    [GeneratedRegex(@"^\s*CREATE\s+(?:TEMP(?:ORARY)?\s+)?VIEW\s+(?:IF\s+NOT\s+EXISTS\s+)?(?:(?:""(?:""""|[^""])*""|`(?:``|[^`])*`|\[[^\]]+\]|[A-Za-z0-9_]+)\s*\.\s*)?(?:""(?:""""|[^""])*""|`(?:``|[^`])*`|\[[^\]]+\]|[A-Za-z0-9_]+)(?:\s*\([^)]*\))?\s+AS\s+", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex CreateViewHeaderRegex();

    [GeneratedRegex(@"CONSTRAINT\s+[""`\[\]]?([A-Za-z0-9_]+)[""`\[\]]?\s+PRIMARY\s+KEY", RegexOptions.IgnoreCase)]
    private static partial Regex PrimaryKeyConstraintNameRegex();

    [GeneratedRegex(@"CONSTRAINT\s+[""`\[\]]?([A-Za-z0-9_]+)[""`\[\]]?\s+FOREIGN\s+KEY\s*\(([^)]*)\)\s*REFERENCES\s+[""`\[\]]?([A-Za-z0-9_]+)[""`\[\]]?", RegexOptions.IgnoreCase)]
    private static partial Regex ForeignKeyConstraintNameRegex();

    [GeneratedRegex(@"(?:CONSTRAINT\s+[""`\[\]]?([A-Za-z0-9_]+)[""`\[\]]?\s+)?\bCHECK\s*\(", RegexOptions.IgnoreCase)]
    private static partial Regex CheckConstraintRegex();

    public async Task<DatabaseSnapshot> SnapshotAsync(IDatabaseConnection connection, string? schemaName = null, CancellationToken ct = default)
    {
        var tables = new List<TableSnapshot>();
        var views = new List<ViewSnapshot>();

        var objects = await connection.ExecuteQueryAsync(
            "SELECT type, name, sql FROM sqlite_master WHERE type IN ('table', 'view') AND name NOT LIKE 'sqlite_%' ORDER BY name",
            ct: ct).ConfigureAwait(false);

        var typeOrd = objects.GetColumnIndex("type");
        var nameOrd = objects.GetColumnIndex("name");
        var sqlOrd = objects.GetColumnIndex("sql");

        for (var i = 0; i < objects.Rows.Count; i++)
        {
            var row = objects.Rows[i];
            var type = GetStringAt(row, typeOrd);
            var name = GetStringAt(row, nameOrd);
            var ddl = GetStringAt(row, sqlOrd);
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

        var cidOrd = colInfo.GetColumnIndex("cid");
        var colNameOrd = colInfo.GetColumnIndex("name");
        var colTypeOrd = colInfo.GetColumnIndex("type");
        var notNullOrd = colInfo.GetColumnIndex("notnull");
        var dfltOrd = colInfo.GetColumnIndex("dflt_value");
        var pkOrd = colInfo.GetColumnIndex("pk");

        for (var i = 0; i < colInfo.Rows.Count; i++)
        {
            var row = colInfo.Rows[i];
            var colName = GetStringAt(row, colNameOrd) ?? string.Empty;
            var colType = GetStringAt(row, colTypeOrd) ?? string.Empty;
            var notNull = GetInt32At(row, notNullOrd) != 0;
            var dflt = NormalizeDefaultValue(GetStringAt(row, dfltOrd));
            var pkOrder = GetInt32At(row, pkOrd);
            var cid = GetInt32At(row, cidOrd);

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
            if (pkParts.Count > 1)
            {
                pkParts.Sort((a, b) => a.Order.CompareTo(b.Order));
            }

            var pkCols = new string[pkParts.Count];
            for (var i = 0; i < pkParts.Count; i++)
            {
                pkCols[i] = pkParts[i].Name;
            }

            primaryKey = new PrimaryKeySnapshot
            {
                Name = ExtractPrimaryKeyConstraintName(ddl) ?? $"PK_{tableName}",
                TableName = tableName,
                ColumnNames = pkCols
            };
        }

        // Foreign Keys
        var fkInfo = await connection.ExecuteQueryAsync($"PRAGMA foreign_key_list({quotedTable})", ct: ct).ConfigureAwait(false);
        var fkGroups = new Dictionary<int, List<(int Seq, string FromCol, string RefTable, string ToCol, string? OnDelete, string? OnUpdate)>>();
        if (fkInfo.Rows.Count > 0)
        {
            var fkIdOrd = fkInfo.GetColumnIndex("id");
            var fkSeqOrd = fkInfo.GetColumnIndex("seq");
            var fkFromOrd = fkInfo.GetColumnIndex("from");
            var fkTableOrd = fkInfo.GetColumnIndex("table");
            var fkToOrd = fkInfo.GetColumnIndex("to");
            var fkOnDeleteOrd = fkInfo.GetColumnIndex("on_delete");
            var fkOnUpdateOrd = fkInfo.GetColumnIndex("on_update");

            for (var i = 0; i < fkInfo.Rows.Count; i++)
            {
                var row = fkInfo.Rows[i];
                var id = GetInt32At(row, fkIdOrd);
                var seq = GetInt32At(row, fkSeqOrd);
                var fromCol = GetStringAt(row, fkFromOrd) ?? string.Empty;
                var refTable = GetStringAt(row, fkTableOrd) ?? string.Empty;
                var toCol = GetStringAt(row, fkToOrd) ?? string.Empty;
                var onDelete = GetStringAt(row, fkOnDeleteOrd);
                var onUpdate = GetStringAt(row, fkOnUpdateOrd);

                if (!fkGroups.TryGetValue(id, out var list))
                {
                    list = [];
                    fkGroups[id] = list;
                }

                list.Add((seq, fromCol, refTable, toCol, onDelete, onUpdate));
            }
        }

        var foreignKeys = new List<ForeignKeySnapshot>(fkGroups.Count);
        foreach (var (_, parts) in fkGroups.OrderBy(kv => kv.Key))
        {
            if (parts.Count > 1)
            {
                parts.Sort((a, b) => a.Seq.CompareTo(b.Seq));
            }

            var first = parts[0];
            var baseCols = new string[parts.Count];
            var refCols = new string[parts.Count];
            for (var i = 0; i < parts.Count; i++)
            {
                baseCols[i] = parts[i].FromCol;
                refCols[i] = parts[i].ToCol;
            }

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

        if (idxList.Rows.Count > 0)
        {
            var idxNameOrd = idxList.GetColumnIndex("name");
            var idxUniqueOrd = idxList.GetColumnIndex("unique");
            var idxOriginOrd = idxList.GetColumnIndex("origin");

            for (var i = 0; i < idxList.Rows.Count; i++)
            {
                var row = idxList.Rows[i];
                var idxName = GetStringAt(row, idxNameOrd);
                if (string.IsNullOrEmpty(idxName))
                {
                    continue;
                }

                var isUnique = GetInt32At(row, idxUniqueOrd) != 0;
                var origin = GetStringAt(row, idxOriginOrd) ?? "c";

                if (origin.Equals("pk", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var idxColsQuery = await connection.ExecuteQueryAsync($"PRAGMA index_info({QuoteSqlite(idxName)})", ct: ct).ConfigureAwait(false);
                var cols = new List<(int SeqNo, string Name)>(idxColsQuery.Rows.Count);
                if (idxColsQuery.Rows.Count > 0)
                {
                    var seqNoOrd = idxColsQuery.GetColumnIndex("seqno");
                    var infoNameOrd = idxColsQuery.GetColumnIndex("name");
                    for (var c = 0; c < idxColsQuery.Rows.Count; c++)
                    {
                        var infoRow = idxColsQuery.Rows[c];
                        var seqNo = GetInt32At(infoRow, seqNoOrd);
                        var colName = GetStringAt(infoRow, infoNameOrd);
                        if (!string.IsNullOrEmpty(colName))
                        {
                            cols.Add((seqNo, colName));
                        }
                    }
                }

                if (cols.Count > 1)
                {
                    cols.Sort((a, b) => a.SeqNo.CompareTo(b.SeqNo));
                }

                var orderedCols = new string[cols.Count];
                for (var c = 0; c < cols.Count; c++)
                {
                    orderedCols[c] = cols[c].Name;
                }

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
        var nameOrd = result.GetColumnIndex("name");
        for (var i = 0; i < result.Rows.Count; i++)
        {
            if (string.Equals(GetStringAt(result.Rows[i], nameOrd), columnName, StringComparison.OrdinalIgnoreCase))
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
            var idxNameOrd = idxList.GetColumnIndex("name");
            for (var i = 0; i < idxList.Rows.Count; i++)
            {
                var name = GetStringAt(idxList.Rows[i], idxNameOrd);
                if (string.IsNullOrEmpty(name))
                {
                    continue;
                }

                var info = await connection.ExecuteQueryAsync($"PRAGMA index_info({QuoteSqlite(name)})", ct: ct).ConfigureAwait(false);
                var seqOrd = info.GetColumnIndex("seqno");
                var colNameOrd = info.GetColumnIndex("name");
                var cols = new List<(int Seq, string Name)>(info.Rows.Count);
                for (var c = 0; c < info.Rows.Count; c++)
                {
                    var row = info.Rows[c];
                    cols.Add((GetInt32At(row, seqOrd), GetStringAt(row, colNameOrd) ?? string.Empty));
                }

                if (cols.Count > 1)
                {
                    cols.Sort((a, b) => a.Seq.CompareTo(b.Seq));
                }

                if (cols.Count == expected.Length)
                {
                    var allMatch = true;
                    for (var c = 0; c < expected.Length; c++)
                    {
                        if (!cols[c].Name.Equals(expected[c], StringComparison.OrdinalIgnoreCase))
                        {
                            allMatch = false;
                            break;
                        }
                    }

                    if (allMatch)
                    {
                        return true;
                    }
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

        var m = CreateViewHeaderRegex().Match(ddl);
        var body = m.Success ? ddl[m.Length..] : ddl;
        return body.Trim().TrimEnd(';').Trim();
    }

    private static string QuoteSqlite(string name) =>
        name.IndexOf('"') < 0
            ? $"\"{name}\""
            : $"\"{name.Replace("\"", "\"\"", StringComparison.Ordinal)}\"";

    private static string? NormalizeFkAction(string? action) =>
        string.IsNullOrWhiteSpace(action) || action.Equals("NO ACTION", StringComparison.OrdinalIgnoreCase)
            ? null
            : action.ToUpperInvariant();

    private static string? ExtractPrimaryKeyConstraintName(string? ddl)
    {
        if (string.IsNullOrWhiteSpace(ddl))
        {
            return null;
        }

        var m = PrimaryKeyConstraintNameRegex().Match(ddl);
        return m.Success ? m.Groups[1].Value : null;
    }

    private static string? ExtractForeignKeyNameFromDdl(string? ddl, string firstColumn, string refTable)
    {
        if (string.IsNullOrWhiteSpace(ddl))
        {
            return null;
        }

        foreach (Match m in ForeignKeyConstraintNameRegex().Matches(ddl))
        {
            if (!m.Groups[3].ValueSpan.Equals(refTable.AsSpan(), StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (ContainsIdentifierToken(m.Groups[2].ValueSpan, firstColumn.AsSpan()))
            {
                return m.Groups[1].Value;
            }
        }

        return null;
    }

    private static bool ContainsIdentifierToken(ReadOnlySpan<char> list, ReadOnlySpan<char> target)
    {
        var pos = 0;
        while (pos < list.Length)
        {
            var rel = list[pos..].IndexOf(target, StringComparison.OrdinalIgnoreCase);
            if (rel < 0)
            {
                return false;
            }

            var start = pos + rel;
            var end = start + target.Length;
            var beforeOk = start == 0 || (!char.IsAsciiLetterOrDigit(list[start - 1]) && list[start - 1] != '_');
            var afterOk = end >= list.Length || (!char.IsAsciiLetterOrDigit(list[end]) && list[end] != '_');
            if (beforeOk && afterOk)
            {
                return true;
            }

            pos = end;
        }

        return false;
    }

    internal static List<CheckConstraintSnapshot> ParseCheckConstraints(string tableName, string? ddl)
    {
        var results = new List<CheckConstraintSnapshot>();
        if (string.IsNullOrWhiteSpace(ddl))
        {
            return results;
        }

        var regex = CheckConstraintRegex();
        var idx = 0;
        var counter = 1;
        while (idx < ddl.Length)
        {
            var m = regex.Match(ddl, idx);
            if (!m.Success)
            {
                break;
            }

            var constraintName = m.Groups[1].Success ? m.Groups[1].Value : $"chk_{tableName}_{counter++}";
            var openParen = m.Index + m.Length - 1;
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

    private static string? GetStringAt(IReadOnlyList<object?> row, int ordinal)
    {
        if (ordinal < 0 || ordinal >= row.Count)
        {
            return null;
        }

        var value = row[ordinal];
        return value is null || value == DBNull.Value ? null : Convert.ToString(value, CultureInfo.InvariantCulture);
    }

    private static int GetInt32At(IReadOnlyList<object?> row, int ordinal, int defaultValue = 0)
    {
        if (ordinal < 0 || ordinal >= row.Count)
        {
            return defaultValue;
        }

        var value = row[ordinal];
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
