using System.Text;
using System.Text.Json;
using DotSchema.Core.Abstractions;
using DotSchema.Core.Changes;
using DotSchema.Core.Model;
using DotSchema.Core.Serialization;
using DotSchema.Core.Snapshot;

namespace DotSchema.Engine;

/// <summary>
/// Captures and formats database schema snapshots using zero-reflection JSON serialization.
/// </summary>
public sealed class SnapshotService
{
    public async Task<SnapshotResult> CaptureAsync(
        IDatabaseConnection connection,
        ISchemaIntrospector introspector,
        string? schemaName,
        string? format,
        CancellationToken ct = default)
    {
        var snapshot = await introspector.SnapshotAsync(connection, schemaName, ct);
        var formatted = FormatSnapshot(snapshot, format);
        return new SnapshotResult(snapshot, formatted);
    }

    public static string FormatSnapshot(DatabaseSnapshot snapshot, string? format)
    {
        if (string.Equals(format, "text", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(format, "txt", StringComparison.OrdinalIgnoreCase))
        {
            return FormatSnapshotText(snapshot);
        }

        return JsonSerializer.Serialize(snapshot, DotSchemaJsonContext.Default.DatabaseSnapshot);
    }

    public static string FormatSnapshotText(DatabaseSnapshot snapshot)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"Database: {snapshot.DatabaseProductName} {snapshot.DatabaseProductVersion} ({snapshot.DialectName})");
        if (!string.IsNullOrWhiteSpace(snapshot.DefaultSchemaName))
        {
            sb.AppendLine($"Default Schema: {snapshot.DefaultSchemaName}");
        }

        sb.AppendLine($"Captured At: {snapshot.CapturedAtUtc:u}");
        sb.AppendLine();

        foreach (var schema in snapshot.Schemas.OrderBy(s => s.Name, StringComparer.OrdinalIgnoreCase))
        {
            sb.AppendLine($"Schema: {schema.Name}");
            if (schema.Tables.Count > 0)
            {
                sb.AppendLine($"  Tables ({schema.Tables.Count}):");
                foreach (var tbl in schema.Tables.OrderBy(t => t.Name, StringComparer.OrdinalIgnoreCase))
                {
                    sb.AppendLine($"    - {tbl.Name}");
                    foreach (var col in tbl.Columns.OrderBy(c => c.OrdinalPosition))
                    {
                        var nullable = col.Nullable ? "NULL" : "NOT NULL";
                        var def = col.DefaultValue is not null ? $" DEFAULT {col.DefaultValue}" : string.Empty;
                        var ai = col.AutoIncrement ? " AUTO_INCREMENT" : string.Empty;
                        sb.AppendLine($"        {col.Name} {col.DataType} {nullable}{def}{ai}");
                    }

                    if (tbl.PrimaryKey is not null)
                    {
                        sb.AppendLine($"        PK ({tbl.PrimaryKey.Name ?? "unnamed"}): {string.Join(", ", tbl.PrimaryKey.ColumnNames)}");
                    }

                    foreach (var fk in tbl.ForeignKeys.OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase))
                    {
                        sb.AppendLine($"        FK {fk.Name}: ({string.Join(", ", fk.BaseColumnNames)}) -> {fk.ReferencedTableName}({string.Join(", ", fk.ReferencedColumnNames)})");
                    }

                    foreach (var uq in tbl.UniqueConstraints.OrderBy(u => u.Name, StringComparer.OrdinalIgnoreCase))
                    {
                        sb.AppendLine($"        UQ {uq.Name}: ({string.Join(", ", uq.ColumnNames)})");
                    }

                    foreach (var chk in tbl.CheckConstraints.OrderBy(c => c.Name, StringComparer.OrdinalIgnoreCase))
                    {
                        sb.AppendLine($"        CHK {chk.Name}: {chk.Expression}");
                    }

                    foreach (var idx in tbl.Indexes.OrderBy(i => i.Name, StringComparer.OrdinalIgnoreCase))
                    {
                        var uniq = idx.Unique ? "UNIQUE " : string.Empty;
                        sb.AppendLine($"        {uniq}INDEX {idx.Name}: ({string.Join(", ", idx.ColumnNames)})");
                    }
                }
            }

            if (schema.Views.Count > 0)
            {
                sb.AppendLine($"  Views ({schema.Views.Count}):");
                foreach (var view in schema.Views.OrderBy(v => v.Name, StringComparer.OrdinalIgnoreCase))
                {
                    sb.AppendLine($"    - {view.Name}");
                }
            }

            if (schema.Sequences.Count > 0)
            {
                sb.AppendLine($"  Sequences ({schema.Sequences.Count}):");
                foreach (var seq in schema.Sequences.OrderBy(s => s.Name, StringComparer.OrdinalIgnoreCase))
                {
                    sb.AppendLine($"    - {seq.Name} (start={seq.StartValue?.ToString() ?? "default"}, inc={seq.IncrementBy?.ToString() ?? "default"})");
                }
            }
        }

        return sb.ToString();
    }
}

/// <summary>
/// Performs structural diffing between a reference and target <see cref="DatabaseSnapshot"/>
/// with <see cref="DiffTypes"/> filtering and generates dependency-ordered <see cref="ChangeBase"/> actions.
/// </summary>
public sealed class DiffEngine
{
    public DiffResult Compare(
        DatabaseSnapshot reference,
        DatabaseSnapshot target,
        DiffTypes diffTypes = DiffTypes.AllSchema,
        string? trackingTableName = "DATABASECHANGELOG",
        string? trackingLockTableName = "DATABASECHANGELOGLOCK")
    {
        var objectChanges = new List<DiffObjectChange>();
        var generated = new List<ChangeBase>();

        // Ordered buckets for dependency-safe change generation
        var createSequences = new List<ChangeBase>();
        var createTables = new List<ChangeBase>();
        var alterColumns = new List<ChangeBase>();
        var addPrimaryKeys = new List<ChangeBase>();
        var addUniques = new List<ChangeBase>();
        var addChecks = new List<ChangeBase>();
        var createIndexes = new List<ChangeBase>();
        var addForeignKeys = new List<ChangeBase>();
        var createViews = new List<ChangeBase>();

        var dropViews = new List<ChangeBase>();
        var dropForeignKeys = new List<ChangeBase>();
        var dropIndexes = new List<ChangeBase>();
        var dropChecks = new List<ChangeBase>();
        var dropUniques = new List<ChangeBase>();
        var dropPrimaryKeys = new List<ChangeBase>();
        var dropColumns = new List<ChangeBase>();
        var dropTables = new List<ChangeBase>();
        var dropSequences = new List<ChangeBase>();

        bool IsTrackingTable(string name) =>
            (trackingTableName is not null && name.Equals(trackingTableName, StringComparison.OrdinalIgnoreCase)) ||
            (trackingLockTableName is not null && name.Equals(trackingLockTableName, StringComparison.OrdinalIgnoreCase));

        var refSchemas = reference.Schemas.ToDictionary(s => s.Name, StringComparer.OrdinalIgnoreCase);
        var tgtSchemas = target.Schemas.ToDictionary(s => s.Name, StringComparer.OrdinalIgnoreCase);
        var allSchemaNames = refSchemas.Keys.Union(tgtSchemas.Keys, StringComparer.OrdinalIgnoreCase)
            .OrderBy(n => n, StringComparer.OrdinalIgnoreCase);

        foreach (var schemaName in allSchemaNames)
        {
            refSchemas.TryGetValue(schemaName, out var refSchema);
            tgtSchemas.TryGetValue(schemaName, out var tgtSchema);

            var refSeqs = (refSchema?.Sequences ?? []).ToDictionary(s => s.Name, StringComparer.OrdinalIgnoreCase);
            var tgtSeqs = (tgtSchema?.Sequences ?? []).ToDictionary(s => s.Name, StringComparer.OrdinalIgnoreCase);

            if (diffTypes.HasFlag(DiffTypes.Sequences))
            {
                foreach (var (name, rSeq) in refSeqs.OrderBy(k => k.Key, StringComparer.OrdinalIgnoreCase))
                {
                    if (!tgtSeqs.TryGetValue(name, out var tSeq))
                    {
                        objectChanges.Add(new DiffObjectChange
                        {
                            ObjectType = "sequence",
                            ObjectName = name,
                            SchemaName = schemaName,
                            Kind = DiffChangeKind.Missing
                        });
                        createSequences.Add(new CreateSequenceChange
                        {
                            SchemaName = rSeq.SchemaName,
                            SequenceName = rSeq.Name,
                            StartValue = rSeq.StartValue,
                            IncrementBy = rSeq.IncrementBy,
                            MinValue = rSeq.MinValue,
                            MaxValue = rSeq.MaxValue,
                            Cycle = rSeq.Cycle,
                            CacheSize = rSeq.CacheSize
                        });
                    }
                    else if (rSeq.IncrementBy != tSeq.IncrementBy || rSeq.MinValue != tSeq.MinValue || rSeq.MaxValue != tSeq.MaxValue || rSeq.Cycle != tSeq.Cycle)
                    {
                        objectChanges.Add(new DiffObjectChange
                        {
                            ObjectType = "sequence",
                            ObjectName = name,
                            SchemaName = schemaName,
                            Kind = DiffChangeKind.Changed,
                            Details = new Dictionary<string, string>
                            {
                                ["incrementBy"] = $"{tSeq.IncrementBy} -> {rSeq.IncrementBy}"
                            }
                        });
                        createSequences.Add(new AlterSequenceChange
                        {
                            SchemaName = rSeq.SchemaName,
                            SequenceName = rSeq.Name,
                            IncrementBy = rSeq.IncrementBy,
                            MinValue = rSeq.MinValue,
                            MaxValue = rSeq.MaxValue,
                            Cycle = rSeq.Cycle,
                            CacheSize = rSeq.CacheSize
                        });
                    }
                }

                foreach (var (name, tSeq) in tgtSeqs.OrderBy(k => k.Key, StringComparer.OrdinalIgnoreCase))
                {
                    if (!refSeqs.ContainsKey(name))
                    {
                        objectChanges.Add(new DiffObjectChange
                        {
                            ObjectType = "sequence",
                            ObjectName = name,
                            SchemaName = schemaName,
                            Kind = DiffChangeKind.Unexpected
                        });
                        dropSequences.Add(new DropSequenceChange
                        {
                            SchemaName = tSeq.SchemaName,
                            SequenceName = tSeq.Name
                        });
                    }
                }
            }

            var refTables = (refSchema?.Tables ?? [])
                .Where(t => !IsTrackingTable(t.Name))
                .ToDictionary(t => t.Name, StringComparer.OrdinalIgnoreCase);
            var tgtTables = (tgtSchema?.Tables ?? [])
                .Where(t => !IsTrackingTable(t.Name))
                .ToDictionary(t => t.Name, StringComparer.OrdinalIgnoreCase);

            foreach (var (tableName, rTable) in refTables.OrderBy(k => k.Key, StringComparer.OrdinalIgnoreCase))
            {
                if (!tgtTables.TryGetValue(tableName, out var tTable))
                {
                    var inlinedUniqueNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    if (diffTypes.HasFlag(DiffTypes.Tables))
                    {
                        objectChanges.Add(new DiffObjectChange
                        {
                            ObjectType = "table",
                            ObjectName = tableName,
                            SchemaName = schemaName,
                            Kind = DiffChangeKind.Missing
                        });

                        if (diffTypes.HasFlag(DiffTypes.UniqueConstraints))
                        {
                            foreach (var uq in rTable.UniqueConstraints)
                            {
                                if (IsInlineableSqliteAutoUnique(uq))
                                {
                                    inlinedUniqueNames.Add(uq.Name);
                                }
                            }
                        }

                        createTables.Add(BuildCreateTableChange(rTable, inlinedUniqueNames.Count > 0));

                        if (rTable.PrimaryKey is not null && rTable.PrimaryKey.ColumnNames.Count > 1)
                        {
                            addPrimaryKeys.Add(new AddPrimaryKeyChange
                            {
                                SchemaName = rTable.SchemaName,
                                TableName = rTable.Name,
                                ConstraintName = rTable.PrimaryKey.Name,
                                ColumnNames = string.Join(", ", rTable.PrimaryKey.ColumnNames)
                            });
                        }
                    }

                    if (diffTypes.HasFlag(DiffTypes.UniqueConstraints))
                    {
                        foreach (var uq in rTable.UniqueConstraints.OrderBy(u => u.Name, StringComparer.OrdinalIgnoreCase))
                        {
                            if (inlinedUniqueNames.Contains(uq.Name))
                            {
                                continue;
                            }

                            addUniques.Add(new AddUniqueConstraintChange
                            {
                                SchemaName = rTable.SchemaName,
                                TableName = rTable.Name,
                                ConstraintName = uq.Name,
                                ColumnNames = string.Join(", ", uq.ColumnNames)
                            });
                        }
                    }

                    if (diffTypes.HasFlag(DiffTypes.CheckConstraints))
                    {
                        foreach (var chk in rTable.CheckConstraints.OrderBy(c => c.Name, StringComparer.OrdinalIgnoreCase))
                        {
                            addChecks.Add(new AddCheckConstraintChange
                            {
                                SchemaName = rTable.SchemaName,
                                TableName = rTable.Name,
                                ConstraintName = chk.Name,
                                ConstraintBody = chk.Expression
                            });
                        }
                    }

                    if (diffTypes.HasFlag(DiffTypes.Indexes))
                    {
                        foreach (var idx in rTable.Indexes.OrderBy(i => i.Name, StringComparer.OrdinalIgnoreCase))
                        {
                            createIndexes.Add(BuildCreateIndexChange(rTable, idx));
                        }
                    }

                    if (diffTypes.HasFlag(DiffTypes.ForeignKeys))
                    {
                        foreach (var fk in rTable.ForeignKeys.OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase))
                        {
                            addForeignKeys.Add(BuildAddForeignKeyChange(rTable, fk));
                        }
                    }

                    continue;
                }

                // Compare existing table elements
                if (diffTypes.HasFlag(DiffTypes.Columns))
                {
                    CompareColumns(
                        rTable, tTable, schemaName, objectChanges, alterColumns, dropColumns);
                }

                if (diffTypes.HasFlag(DiffTypes.PrimaryKeys))
                {
                    ComparePrimaryKey(
                        rTable, tTable, schemaName, objectChanges, addPrimaryKeys, dropPrimaryKeys);
                }

                if (diffTypes.HasFlag(DiffTypes.UniqueConstraints))
                {
                    CompareUniqueConstraints(
                        rTable, tTable, schemaName, objectChanges, addUniques, dropUniques);
                }

                if (diffTypes.HasFlag(DiffTypes.CheckConstraints))
                {
                    CompareCheckConstraints(
                        rTable, tTable, schemaName, objectChanges, addChecks, dropChecks);
                }

                if (diffTypes.HasFlag(DiffTypes.Indexes))
                {
                    CompareIndexes(
                        rTable, tTable, schemaName, objectChanges, createIndexes, dropIndexes);
                }

                if (diffTypes.HasFlag(DiffTypes.ForeignKeys))
                {
                    CompareForeignKeys(
                        rTable, tTable, schemaName, objectChanges, addForeignKeys, dropForeignKeys);
                }
            }

            if (diffTypes.HasFlag(DiffTypes.Tables))
            {
                foreach (var (tableName, tTable) in tgtTables.OrderBy(k => k.Key, StringComparer.OrdinalIgnoreCase))
                {
                    if (!refTables.ContainsKey(tableName))
                    {
                        objectChanges.Add(new DiffObjectChange
                        {
                            ObjectType = "table",
                            ObjectName = tableName,
                            SchemaName = schemaName,
                            Kind = DiffChangeKind.Unexpected
                        });
                        foreach (var fk in tTable.ForeignKeys.OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase))
                        {
                            dropForeignKeys.Add(new DropForeignKeyConstraintChange
                            {
                                BaseTableSchemaName = tTable.SchemaName,
                                BaseTableName = tTable.Name,
                                ConstraintName = fk.Name
                            });
                        }

                        dropTables.Add(new DropTableChange
                        {
                            SchemaName = tTable.SchemaName,
                            TableName = tTable.Name
                        });
                    }
                }
            }

            if (diffTypes.HasFlag(DiffTypes.Views))
            {
                var refViews = (refSchema?.Views ?? []).ToDictionary(v => v.Name, StringComparer.OrdinalIgnoreCase);
                var tgtViews = (tgtSchema?.Views ?? []).ToDictionary(v => v.Name, StringComparer.OrdinalIgnoreCase);

                foreach (var (name, rView) in refViews.OrderBy(k => k.Key, StringComparer.OrdinalIgnoreCase))
                {
                    if (!tgtViews.TryGetValue(name, out var tView))
                    {
                        objectChanges.Add(new DiffObjectChange
                        {
                            ObjectType = "view",
                            ObjectName = name,
                            SchemaName = schemaName,
                            Kind = DiffChangeKind.Missing
                        });
                        createViews.Add(new CreateViewChange
                        {
                            SchemaName = rView.SchemaName,
                            ViewName = rView.Name,
                            SelectQuery = rView.Definition,
                            ReplaceIfExists = true
                        });
                    }
                    else if (!NormalizeSqlEq(rView.Definition, tView.Definition))
                    {
                        objectChanges.Add(new DiffObjectChange
                        {
                            ObjectType = "view",
                            ObjectName = name,
                            SchemaName = schemaName,
                            Kind = DiffChangeKind.Changed,
                            Details = new Dictionary<string, string>
                            {
                                ["definition"] = "View SQL definition differs."
                            }
                        });
                        createViews.Add(new CreateViewChange
                        {
                            SchemaName = rView.SchemaName,
                            ViewName = rView.Name,
                            SelectQuery = rView.Definition,
                            ReplaceIfExists = true
                        });
                    }
                }

                foreach (var (name, tView) in tgtViews.OrderBy(k => k.Key, StringComparer.OrdinalIgnoreCase))
                {
                    if (!refViews.ContainsKey(name))
                    {
                        objectChanges.Add(new DiffObjectChange
                        {
                            ObjectType = "view",
                            ObjectName = name,
                            SchemaName = schemaName,
                            Kind = DiffChangeKind.Unexpected
                        });
                        dropViews.Add(new DropViewChange
                        {
                            SchemaName = tView.SchemaName,
                            ViewName = tView.Name,
                            IfExists = true
                        });
                    }
                }
            }
        }

        // Dependency-safe assembly order
        generated.AddRange(dropViews);
        generated.AddRange(dropForeignKeys);
        generated.AddRange(dropIndexes);
        generated.AddRange(dropChecks);
        generated.AddRange(dropUniques);
        generated.AddRange(dropPrimaryKeys);
        generated.AddRange(dropColumns);
        generated.AddRange(dropTables);
        generated.AddRange(dropSequences);

        generated.AddRange(createSequences);
        generated.AddRange(createTables);
        generated.AddRange(alterColumns);
        generated.AddRange(addPrimaryKeys);
        generated.AddRange(addUniques);
        generated.AddRange(addChecks);
        generated.AddRange(createIndexes);
        generated.AddRange(addForeignKeys);
        generated.AddRange(createViews);

        return new DiffResult
        {
            ReferenceDatabase = $"{reference.DatabaseProductName} ({reference.DialectName})",
            TargetDatabase = $"{target.DatabaseProductName} ({target.DialectName})",
            Changes = objectChanges,
            GeneratedChanges = generated
        };
    }

    public static string FormatDiffText(DiffResult diff)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"Reference Database: {diff.ReferenceDatabase}");
        sb.AppendLine($"Comparison Database: {diff.TargetDatabase}");
        sb.AppendLine();

        if (diff.AreEqual)
        {
            sb.AppendLine("No differences found.");
            return sb.ToString();
        }

        foreach (var group in diff.Changes.GroupBy(c => c.Kind).OrderBy(g => g.Key))
        {
            sb.AppendLine($"{group.Key} Objects ({group.Count()}):");
            foreach (var item in group)
            {
                var parent = item.ParentName is not null ? $"{item.ParentName}." : string.Empty;
                var schema = item.SchemaName is not null ? $"{item.SchemaName}." : string.Empty;
                var details = item.Details.Count > 0
                    ? $" [{string.Join(", ", item.Details.Select(kv => $"{kv.Key}: {kv.Value}"))}]"
                    : string.Empty;
                sb.AppendLine($"  - [{item.ObjectType}] {schema}{parent}{item.ObjectName}{details}");
            }

            sb.AppendLine();
        }

        return sb.ToString();
    }

    private static void CompareColumns(
        TableSnapshot rTable,
        TableSnapshot tTable,
        string schemaName,
        List<DiffObjectChange> changes,
        List<ChangeBase> alterColumns,
        List<ChangeBase> dropColumns)
    {
        var rCols = rTable.Columns.ToDictionary(c => c.Name, StringComparer.OrdinalIgnoreCase);
        var tCols = tTable.Columns.ToDictionary(c => c.Name, StringComparer.OrdinalIgnoreCase);

        foreach (var (colName, rCol) in rCols.OrderBy(k => k.Key, StringComparer.OrdinalIgnoreCase))
        {
            if (!tCols.TryGetValue(colName, out var tCol))
            {
                changes.Add(new DiffObjectChange
                {
                    ObjectType = "column",
                    ObjectName = colName,
                    ParentName = rTable.Name,
                    SchemaName = schemaName,
                    Kind = DiffChangeKind.Missing
                });
                alterColumns.Add(new AddColumnChange
                {
                    SchemaName = rTable.SchemaName,
                    TableName = rTable.Name,
                    Columns = [ToColumnConfig(rCol, isPrimaryKey: false)]
                });
                continue;
            }

            var details = new Dictionary<string, string>(StringComparer.Ordinal);
            if (!string.Equals(rCol.DataType.Trim(), tCol.DataType.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                details["type"] = $"{tCol.DataType} -> {rCol.DataType}";
                alterColumns.Add(new ModifyDataTypeChange
                {
                    SchemaName = rTable.SchemaName,
                    TableName = rTable.Name,
                    ColumnName = rCol.Name,
                    NewDataType = rCol.DataType
                });
            }

            if (rCol.Nullable != tCol.Nullable)
            {
                details["nullable"] = $"{tCol.Nullable} -> {rCol.Nullable}";
                if (!rCol.Nullable)
                {
                    alterColumns.Add(new AddNotNullConstraintChange
                    {
                        SchemaName = rTable.SchemaName,
                        TableName = rTable.Name,
                        ColumnName = rCol.Name,
                        ColumnDataType = rCol.DataType
                    });
                }
                else
                {
                    alterColumns.Add(new DropNotNullConstraintChange
                    {
                        SchemaName = rTable.SchemaName,
                        TableName = rTable.Name,
                        ColumnName = rCol.Name,
                        ColumnDataType = rCol.DataType
                    });
                }
            }

            if (!string.Equals(rCol.DefaultValue?.Trim(), tCol.DefaultValue?.Trim(), StringComparison.Ordinal))
            {
                details["defaultValue"] = $"{tCol.DefaultValue ?? "NULL"} -> {rCol.DefaultValue ?? "NULL"}";
                if (rCol.DefaultValue is not null)
                {
                    alterColumns.Add(new AddDefaultValueChange
                    {
                        SchemaName = rTable.SchemaName,
                        TableName = rTable.Name,
                        ColumnName = rCol.Name,
                        ColumnDataType = rCol.DataType,
                        DefaultValue = rCol.DefaultValue
                    });
                }
                else
                {
                    alterColumns.Add(new DropDefaultValueChange
                    {
                        SchemaName = rTable.SchemaName,
                        TableName = rTable.Name,
                        ColumnName = rCol.Name,
                        ColumnDataType = rCol.DataType
                    });
                }
            }

            if (details.Count > 0)
            {
                changes.Add(new DiffObjectChange
                {
                    ObjectType = "column",
                    ObjectName = colName,
                    ParentName = rTable.Name,
                    SchemaName = schemaName,
                    Kind = DiffChangeKind.Changed,
                    Details = details
                });
            }
        }

        foreach (var (colName, tCol) in tCols.OrderBy(k => k.Key, StringComparer.OrdinalIgnoreCase))
        {
            if (!rCols.ContainsKey(colName))
            {
                changes.Add(new DiffObjectChange
                {
                    ObjectType = "column",
                    ObjectName = colName,
                    ParentName = tTable.Name,
                    SchemaName = schemaName,
                    Kind = DiffChangeKind.Unexpected
                });
                dropColumns.Add(new DropColumnChange
                {
                    SchemaName = tTable.SchemaName,
                    TableName = tTable.Name,
                    ColumnName = tCol.Name
                });
            }
        }
    }

    private static void ComparePrimaryKey(
        TableSnapshot rTable,
        TableSnapshot tTable,
        string schemaName,
        List<DiffObjectChange> changes,
        List<ChangeBase> addPrimaryKeys,
        List<ChangeBase> dropPrimaryKeys)
    {
        var rCols = rTable.PrimaryKey?.ColumnNames ?? [];
        var tCols = tTable.PrimaryKey?.ColumnNames ?? [];

        if (rCols.Count > 0 && tCols.Count == 0)
        {
            changes.Add(new DiffObjectChange
            {
                ObjectType = "primaryKey",
                ObjectName = rTable.PrimaryKey?.Name ?? $"PK_{rTable.Name}",
                ParentName = rTable.Name,
                SchemaName = schemaName,
                Kind = DiffChangeKind.Missing
            });
            addPrimaryKeys.Add(new AddPrimaryKeyChange
            {
                SchemaName = rTable.SchemaName,
                TableName = rTable.Name,
                ConstraintName = rTable.PrimaryKey?.Name,
                ColumnNames = string.Join(", ", rCols)
            });
        }
        else if (rCols.Count == 0 && tCols.Count > 0)
        {
            changes.Add(new DiffObjectChange
            {
                ObjectType = "primaryKey",
                ObjectName = tTable.PrimaryKey?.Name ?? $"PK_{tTable.Name}",
                ParentName = tTable.Name,
                SchemaName = schemaName,
                Kind = DiffChangeKind.Unexpected
            });
            dropPrimaryKeys.Add(new DropPrimaryKeyChange
            {
                SchemaName = tTable.SchemaName,
                TableName = tTable.Name,
                ConstraintName = tTable.PrimaryKey?.Name
            });
        }
        else if (!rCols.SequenceEqual(tCols, StringComparer.OrdinalIgnoreCase))
        {
            changes.Add(new DiffObjectChange
            {
                ObjectType = "primaryKey",
                ObjectName = rTable.PrimaryKey?.Name ?? $"PK_{rTable.Name}",
                ParentName = rTable.Name,
                SchemaName = schemaName,
                Kind = DiffChangeKind.Changed,
                Details = new Dictionary<string, string>
                {
                    ["columns"] = $"({string.Join(", ", tCols)}) -> ({string.Join(", ", rCols)})"
                }
            });
            dropPrimaryKeys.Add(new DropPrimaryKeyChange
            {
                SchemaName = tTable.SchemaName,
                TableName = tTable.Name,
                ConstraintName = tTable.PrimaryKey?.Name
            });
            addPrimaryKeys.Add(new AddPrimaryKeyChange
            {
                SchemaName = rTable.SchemaName,
                TableName = rTable.Name,
                ConstraintName = rTable.PrimaryKey?.Name,
                ColumnNames = string.Join(", ", rCols)
            });
        }
    }

    private static void CompareUniqueConstraints(
        TableSnapshot rTable,
        TableSnapshot tTable,
        string schemaName,
        List<DiffObjectChange> changes,
        List<ChangeBase> addUniques,
        List<ChangeBase> dropUniques)
    {
        var rUqs = rTable.UniqueConstraints.ToDictionary(u => u.Name, StringComparer.OrdinalIgnoreCase);
        var tUqs = tTable.UniqueConstraints.ToDictionary(u => u.Name, StringComparer.OrdinalIgnoreCase);

        foreach (var (name, rUq) in rUqs.OrderBy(k => k.Key, StringComparer.OrdinalIgnoreCase))
        {
            if (!tUqs.TryGetValue(name, out var tUq))
            {
                changes.Add(new DiffObjectChange
                {
                    ObjectType = "uniqueConstraint",
                    ObjectName = name,
                    ParentName = rTable.Name,
                    SchemaName = schemaName,
                    Kind = DiffChangeKind.Missing
                });
                addUniques.Add(new AddUniqueConstraintChange
                {
                    SchemaName = rTable.SchemaName,
                    TableName = rTable.Name,
                    ConstraintName = rUq.Name,
                    ColumnNames = string.Join(", ", rUq.ColumnNames)
                });
            }
            else if (!rUq.ColumnNames.SequenceEqual(tUq.ColumnNames, StringComparer.OrdinalIgnoreCase))
            {
                changes.Add(new DiffObjectChange
                {
                    ObjectType = "uniqueConstraint",
                    ObjectName = name,
                    ParentName = rTable.Name,
                    SchemaName = schemaName,
                    Kind = DiffChangeKind.Changed
                });
                dropUniques.Add(new DropUniqueConstraintChange
                {
                    SchemaName = tTable.SchemaName,
                    TableName = tTable.Name,
                    ConstraintName = tUq.Name
                });
                addUniques.Add(new AddUniqueConstraintChange
                {
                    SchemaName = rTable.SchemaName,
                    TableName = rTable.Name,
                    ConstraintName = rUq.Name,
                    ColumnNames = string.Join(", ", rUq.ColumnNames)
                });
            }
        }

        foreach (var (name, tUq) in tUqs.OrderBy(k => k.Key, StringComparer.OrdinalIgnoreCase))
        {
            if (!rUqs.ContainsKey(name))
            {
                changes.Add(new DiffObjectChange
                {
                    ObjectType = "uniqueConstraint",
                    ObjectName = name,
                    ParentName = tTable.Name,
                    SchemaName = schemaName,
                    Kind = DiffChangeKind.Unexpected
                });
                dropUniques.Add(new DropUniqueConstraintChange
                {
                    SchemaName = tTable.SchemaName,
                    TableName = tTable.Name,
                    ConstraintName = tUq.Name
                });
            }
        }
    }

    private static void CompareCheckConstraints(
        TableSnapshot rTable,
        TableSnapshot tTable,
        string schemaName,
        List<DiffObjectChange> changes,
        List<ChangeBase> addChecks,
        List<ChangeBase> dropChecks)
    {
        var rChks = rTable.CheckConstraints.ToDictionary(c => c.Name, StringComparer.OrdinalIgnoreCase);
        var tChks = tTable.CheckConstraints.ToDictionary(c => c.Name, StringComparer.OrdinalIgnoreCase);

        foreach (var (name, rChk) in rChks.OrderBy(k => k.Key, StringComparer.OrdinalIgnoreCase))
        {
            if (!tChks.TryGetValue(name, out var tChk))
            {
                changes.Add(new DiffObjectChange
                {
                    ObjectType = "checkConstraint",
                    ObjectName = name,
                    ParentName = rTable.Name,
                    SchemaName = schemaName,
                    Kind = DiffChangeKind.Missing
                });
                addChecks.Add(new AddCheckConstraintChange
                {
                    SchemaName = rTable.SchemaName,
                    TableName = rTable.Name,
                    ConstraintName = rChk.Name,
                    ConstraintBody = rChk.Expression
                });
            }
            else if (!NormalizeSqlEq(rChk.Expression, tChk.Expression))
            {
                changes.Add(new DiffObjectChange
                {
                    ObjectType = "checkConstraint",
                    ObjectName = name,
                    ParentName = rTable.Name,
                    SchemaName = schemaName,
                    Kind = DiffChangeKind.Changed
                });
                dropChecks.Add(new DropCheckConstraintChange
                {
                    SchemaName = tTable.SchemaName,
                    TableName = tTable.Name,
                    ConstraintName = tChk.Name
                });
                addChecks.Add(new AddCheckConstraintChange
                {
                    SchemaName = rTable.SchemaName,
                    TableName = rTable.Name,
                    ConstraintName = rChk.Name,
                    ConstraintBody = rChk.Expression
                });
            }
        }

        foreach (var (name, tChk) in tChks.OrderBy(k => k.Key, StringComparer.OrdinalIgnoreCase))
        {
            if (!rChks.ContainsKey(name))
            {
                changes.Add(new DiffObjectChange
                {
                    ObjectType = "checkConstraint",
                    ObjectName = name,
                    ParentName = tTable.Name,
                    SchemaName = schemaName,
                    Kind = DiffChangeKind.Unexpected
                });
                dropChecks.Add(new DropCheckConstraintChange
                {
                    SchemaName = tTable.SchemaName,
                    TableName = tTable.Name,
                    ConstraintName = tChk.Name
                });
            }
        }
    }

    private static void CompareIndexes(
        TableSnapshot rTable,
        TableSnapshot tTable,
        string schemaName,
        List<DiffObjectChange> changes,
        List<ChangeBase> createIndexes,
        List<ChangeBase> dropIndexes)
    {
        var rIdxs = rTable.Indexes.ToDictionary(i => i.Name, StringComparer.OrdinalIgnoreCase);
        var tIdxs = tTable.Indexes.ToDictionary(i => i.Name, StringComparer.OrdinalIgnoreCase);

        foreach (var (name, rIdx) in rIdxs.OrderBy(k => k.Key, StringComparer.OrdinalIgnoreCase))
        {
            if (!tIdxs.TryGetValue(name, out var tIdx))
            {
                changes.Add(new DiffObjectChange
                {
                    ObjectType = "index",
                    ObjectName = name,
                    ParentName = rTable.Name,
                    SchemaName = schemaName,
                    Kind = DiffChangeKind.Missing
                });
                createIndexes.Add(BuildCreateIndexChange(rTable, rIdx));
            }
            else if (rIdx.Unique != tIdx.Unique || !rIdx.ColumnNames.SequenceEqual(tIdx.ColumnNames, StringComparer.OrdinalIgnoreCase))
            {
                changes.Add(new DiffObjectChange
                {
                    ObjectType = "index",
                    ObjectName = name,
                    ParentName = rTable.Name,
                    SchemaName = schemaName,
                    Kind = DiffChangeKind.Changed
                });
                dropIndexes.Add(new DropIndexChange
                {
                    SchemaName = tTable.SchemaName,
                    TableName = tTable.Name,
                    IndexName = tIdx.Name
                });
                createIndexes.Add(BuildCreateIndexChange(rTable, rIdx));
            }
        }

        foreach (var (name, tIdx) in tIdxs.OrderBy(k => k.Key, StringComparer.OrdinalIgnoreCase))
        {
            if (!rIdxs.ContainsKey(name))
            {
                changes.Add(new DiffObjectChange
                {
                    ObjectType = "index",
                    ObjectName = name,
                    ParentName = tTable.Name,
                    SchemaName = schemaName,
                    Kind = DiffChangeKind.Unexpected
                });
                dropIndexes.Add(new DropIndexChange
                {
                    SchemaName = tTable.SchemaName,
                    TableName = tTable.Name,
                    IndexName = tIdx.Name
                });
            }
        }
    }

    private static void CompareForeignKeys(
        TableSnapshot rTable,
        TableSnapshot tTable,
        string schemaName,
        List<DiffObjectChange> changes,
        List<ChangeBase> addForeignKeys,
        List<ChangeBase> dropForeignKeys)
    {
        var rFks = rTable.ForeignKeys.ToDictionary(f => f.Name, StringComparer.OrdinalIgnoreCase);
        var tFks = tTable.ForeignKeys.ToDictionary(f => f.Name, StringComparer.OrdinalIgnoreCase);

        foreach (var (name, rFk) in rFks.OrderBy(k => k.Key, StringComparer.OrdinalIgnoreCase))
        {
            if (!tFks.TryGetValue(name, out var tFk))
            {
                changes.Add(new DiffObjectChange
                {
                    ObjectType = "foreignKey",
                    ObjectName = name,
                    ParentName = rTable.Name,
                    SchemaName = schemaName,
                    Kind = DiffChangeKind.Missing
                });
                addForeignKeys.Add(BuildAddForeignKeyChange(rTable, rFk));
            }
            else if (!string.Equals(rFk.ReferencedTableName, tFk.ReferencedTableName, StringComparison.OrdinalIgnoreCase) ||
                     !rFk.BaseColumnNames.SequenceEqual(tFk.BaseColumnNames, StringComparer.OrdinalIgnoreCase) ||
                     !rFk.ReferencedColumnNames.SequenceEqual(tFk.ReferencedColumnNames, StringComparer.OrdinalIgnoreCase))
            {
                changes.Add(new DiffObjectChange
                {
                    ObjectType = "foreignKey",
                    ObjectName = name,
                    ParentName = rTable.Name,
                    SchemaName = schemaName,
                    Kind = DiffChangeKind.Changed
                });
                dropForeignKeys.Add(new DropForeignKeyConstraintChange
                {
                    BaseTableSchemaName = tTable.SchemaName,
                    BaseTableName = tTable.Name,
                    ConstraintName = tFk.Name
                });
                addForeignKeys.Add(BuildAddForeignKeyChange(rTable, rFk));
            }
        }

        foreach (var (name, tFk) in tFks.OrderBy(k => k.Key, StringComparer.OrdinalIgnoreCase))
        {
            if (!rFks.ContainsKey(name))
            {
                changes.Add(new DiffObjectChange
                {
                    ObjectType = "foreignKey",
                    ObjectName = name,
                    ParentName = tTable.Name,
                    SchemaName = schemaName,
                    Kind = DiffChangeKind.Unexpected
                });
                dropForeignKeys.Add(new DropForeignKeyConstraintChange
                {
                    BaseTableSchemaName = tTable.SchemaName,
                    BaseTableName = tTable.Name,
                    ConstraintName = tFk.Name
                });
            }
        }
    }

    private static bool IsInlineableSqliteAutoUnique(UniqueConstraintSnapshot uq) =>
        uq.ColumnNames.Count == 1 && uq.Name.StartsWith("sqlite_", StringComparison.OrdinalIgnoreCase);

    internal static CreateTableChange BuildCreateTableChange(TableSnapshot table, bool inlineSqliteUnique = true)
    {
        var pkCols = new HashSet<string>(table.PrimaryKey?.ColumnNames ?? [], StringComparer.OrdinalIgnoreCase);
        var singlePk = pkCols.Count == 1;
        var inlineUniqueCols = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (inlineSqliteUnique)
        {
            foreach (var uq in table.UniqueConstraints)
            {
                if (IsInlineableSqliteAutoUnique(uq))
                {
                    inlineUniqueCols.Add(uq.ColumnNames[0]);
                }
            }
        }

        var columns = table.Columns
            .OrderBy(c => c.OrdinalPosition)
            .Select(c => ToColumnConfig(c, singlePk && pkCols.Contains(c.Name), table.PrimaryKey?.Name, inlineUniqueCols.Contains(c.Name)))
            .ToList();

        return new CreateTableChange
        {
            SchemaName = table.SchemaName,
            TableName = table.Name,
            Remarks = table.Remarks,
            Columns = columns
        };
    }

    internal static CreateIndexChange BuildCreateIndexChange(TableSnapshot table, IndexSnapshot index) => new()
    {
        SchemaName = table.SchemaName,
        TableName = table.Name,
        IndexName = index.Name,
        Unique = index.Unique ? true : null,
        Columns = index.ColumnNames.Select(n => new ColumnConfig { Name = n }).ToList()
    };

    internal static AddForeignKeyConstraintChange BuildAddForeignKeyChange(TableSnapshot table, ForeignKeySnapshot fk) => new()
    {
        BaseTableSchemaName = table.SchemaName,
        BaseTableName = table.Name,
        BaseColumnNames = string.Join(", ", fk.BaseColumnNames),
        ConstraintName = fk.Name,
        ReferencedTableSchemaName = fk.ReferencedTableSchema,
        ReferencedTableName = fk.ReferencedTableName,
        ReferencedColumnNames = string.Join(", ", fk.ReferencedColumnNames),
        OnDelete = fk.OnDelete,
        OnUpdate = fk.OnUpdate
    };

    private static ColumnConfig ToColumnConfig(ColumnSnapshot col, bool isPrimaryKey, string? pkName = null, bool isUnique = false)
    {
        ConstraintsConfig? constraints = null;
        if (!col.Nullable || isPrimaryKey || isUnique)
        {
            constraints = new ConstraintsConfig
            {
                Nullable = col.Nullable ? null : false,
                PrimaryKey = isPrimaryKey ? true : null,
                PrimaryKeyName = isPrimaryKey ? pkName : null,
                Unique = isUnique ? true : null
            };
        }

        return new ColumnConfig
        {
            Name = col.Name,
            Type = col.DataType,
            AutoIncrement = col.AutoIncrement ? true : null,
            DefaultValue = col.DefaultValue,
            Remarks = col.Remarks,
            Constraints = constraints
        };
    }

    private static bool NormalizeSqlEq(string? a, string? b)
    {
        var na = Core.Checksum.CanonicalWriter.NormalizeSql(a ?? string.Empty);
        var nb = Core.Checksum.CanonicalWriter.NormalizeSql(b ?? string.Empty);
        return string.Equals(na, nb, StringComparison.OrdinalIgnoreCase);
    }
}

/// <summary>
/// Converts a <see cref="DiffResult"/> or <see cref="DatabaseSnapshot"/> into a dependency-ordered
/// <see cref="DatabaseChangeLog"/> and serializes it via <see cref="IChangeLogSerializerRegistry"/>.
/// </summary>
public sealed class DiffToChangeLogGenerator
{
    private readonly DiffEngine _diffEngine;

    public DiffToChangeLogGenerator(DiffEngine diffEngine)
    {
        _diffEngine = diffEngine;
    }

    public DatabaseChangeLog GenerateChangeLogFromSnapshot(
        DatabaseSnapshot snapshot,
        string author,
        DiffTypes diffTypes = DiffTypes.AllSchema,
        string? outputFilePath = null)
    {
        var empty = new DatabaseSnapshot
        {
            DatabaseProductName = "empty",
            DialectName = snapshot.DialectName
        };

        var diff = _diffEngine.Compare(snapshot, empty, diffTypes);
        return BuildChangeLogFromChanges(diff.GeneratedChanges, author, outputFilePath);
    }

    public DatabaseChangeLog GenerateChangeLogFromDiff(
        DiffResult diff,
        string author,
        string? outputFilePath = null)
    {
        return BuildChangeLogFromChanges(diff.GeneratedChanges, author, outputFilePath);
    }

    public ChangeLogGenerationResult SerializeAndWrite(
        DatabaseChangeLog changeLog,
        string outputFile,
        IChangeLogSerializerRegistry serializerRegistry,
        IDatabaseDialect? dialect = null,
        string? explicitFormat = null)
    {
        var serializer = !string.IsNullOrWhiteSpace(explicitFormat)
            ? serializerRegistry.GetByFormat(explicitFormat)
            : serializerRegistry.GetByFilePath(outputFile);

        var content = serializer.Serialize(changeLog, dialect);
        var dir = Path.GetDirectoryName(outputFile);
        if (!string.IsNullOrWhiteSpace(dir))
        {
            Directory.CreateDirectory(dir);
        }

        File.WriteAllText(outputFile, content, Encoding.UTF8);
        return new ChangeLogGenerationResult(outputFile, serializer.Format, changeLog.ChangeSets.Count, content);
    }

    private static DatabaseChangeLog BuildChangeLogFromChanges(
        IReadOnlyList<ChangeBase> changes,
        string author,
        string? outputFilePath)
    {
        var timestamp = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var changeSets = new List<ChangeSet>(changes.Count);

        for (var i = 0; i < changes.Count; i++)
        {
            var change = changes[i];
            changeSets.Add(new ChangeSet
            {
                Id = $"{timestamp}-{i + 1}",
                Author = author,
                FilePath = outputFilePath ?? "changelog.xml",
                Changes = [change]
            });
        }

        return new DatabaseChangeLog
        {
            FilePath = outputFilePath ?? "changelog.xml",
            ChangeSets = changeSets
        };
    }
}
