using DotSchema.Core.Changes;
using DotSchema.Core.Model;

namespace DotSchema.Parsers.Common;

internal static class ChangeModelExporter
{
    public static StructuredNode ExportChangeLog(DatabaseChangeLog changeLog)
    {
        var entries = new List<StructuredNode>();

        if (!string.IsNullOrWhiteSpace(changeLog.LogicalFilePath))
        {
            entries.Add(Single("logicalFilePath", StructuredNode.Scalar(changeLog.LogicalFilePath)));
        }

        if (changeLog.ObjectQuotingStrategy.HasValue)
        {
            entries.Add(Single("objectQuotingStrategy", StructuredNode.Scalar(PreconditionModelCodec.FormatQuotingStrategy(changeLog.ObjectQuotingStrategy.Value))));
        }

        if (!string.IsNullOrWhiteSpace(changeLog.Context))
        {
            entries.Add(Single("contextFilter", StructuredNode.Scalar(changeLog.Context)));
        }

        if (!string.IsNullOrWhiteSpace(changeLog.Labels))
        {
            entries.Add(Single("labels", StructuredNode.Scalar(changeLog.Labels)));
        }

        foreach (var prop in changeLog.Properties)
        {
            entries.Add(Single("property", Obj(b =>
            {
                b.Add("name", prop.Name);
                b.Add("value", prop.Value);
                b.Add("file", prop.File);
                b.Add("dbms", prop.Dbms);
                b.Add("context", prop.Context);
                b.Add("labels", prop.Labels);
                b.Add("global", prop.Global, defaultValue: true);
            })));
        }

        if (changeLog.Preconditions is not null)
        {
            entries.Add(Single("preConditions", PreconditionModelCodec.ExportSet(changeLog.Preconditions)));
        }

        foreach (var include in changeLog.Includes)
        {
            entries.Add(Single("include", Obj(b =>
            {
                b.Add("file", include.File);
                b.Add("relativeToChangelogFile", include.RelativeToChangelogFile, defaultValue: false);
                b.Add("contextFilter", include.Context);
                b.Add("labels", include.Labels);
                b.Add("dbms", include.Dbms);
                b.Add("logicalFilePath", include.LogicalFilePath);
                b.Add("errorIfMissing", include.ErrorIfMissing, defaultValue: true);
            })));
        }

        foreach (var includeAll in changeLog.IncludeAlls)
        {
            entries.Add(Single("includeAll", Obj(b =>
            {
                b.Add("path", includeAll.Path);
                b.Add("relativeToChangelogFile", includeAll.RelativeToChangelogFile, defaultValue: false);
                b.Add("contextFilter", includeAll.Context);
                b.Add("labels", includeAll.Labels);
                b.Add("dbms", includeAll.Dbms);
                b.Add("resourceFilter", includeAll.ResourceFilter);
                b.Add("resourceComparator", includeAll.ResourceComparator);
                b.Add("endsWithFilter", includeAll.EndsWithFilter);
                b.Add("minDepth", includeAll.MinDepth);
                b.Add("maxDepth", includeAll.MaxDepth);
                b.Add("errorIfMissingOrEmpty", includeAll.ErrorIfMissingOrEmpty, defaultValue: true);
            })));
        }

        foreach (var mod in changeLog.ModifySqlRules)
        {
            entries.Add(Single("modifySql", ExportModifySqlRule(mod)));
        }

        foreach (var cs in changeLog.ChangeSets)
        {
            entries.Add(Single("changeSet", ExportChangeSet(cs)));
        }

        return Single("databaseChangeLog", StructuredNode.Array(entries));
    }

    public static StructuredNode ExportChangeSet(ChangeSet cs) => Obj(b =>
    {
        b.Add("id", cs.Id);
        b.Add("author", cs.Author);
        b.Add("logicalFilePath", cs.LogicalFilePath);
        b.Add("contextFilter", cs.Context);
        b.Add("labels", cs.Labels);
        b.Add("dbms", cs.Dbms);
        b.Add("comment", cs.Comment);
        b.Add("runAlways", cs.RunAlways, defaultValue: false);
        b.Add("runOnChange", cs.RunOnChange, defaultValue: false);
        b.Add("failOnError", cs.FailOnError, defaultValue: true);
        b.Add("runInTransaction", cs.RunInTransaction, defaultValue: true);
        b.Add("ignore", cs.Ignore, defaultValue: false);

        if (cs.OnValidationFail != OnValidationFail.Halt)
        {
            b.Add("onValidationFail", cs.OnValidationFail == OnValidationFail.MarkRan ? "MARK_RAN" : "HALT");
        }

        if (cs.RunOrder != RunOrder.Default)
        {
            b.Add("runOrder", cs.RunOrder == RunOrder.First ? "first" : "last");
        }

        if (cs.ObjectQuotingStrategy.HasValue)
        {
            b.Add("objectQuotingStrategy", PreconditionModelCodec.FormatQuotingStrategy(cs.ObjectQuotingStrategy.Value));
        }

        b.Add("created", cs.Created);
        b.Add("runWith", cs.RunWith);

        if (cs.ValidCheckSums.Count == 1)
        {
            b.Add("validCheckSum", cs.ValidCheckSums[0]);
        }
        else if (cs.ValidCheckSums.Count > 1)
        {
            b.Add("validCheckSums", StructuredNode.Array(cs.ValidCheckSums.Select(static s => StructuredNode.Scalar(s)).ToList()));
        }

        if (cs.Preconditions is not null)
        {
            b.Add("preConditions", PreconditionModelCodec.ExportSet(cs.Preconditions));
        }

        var changes = new List<StructuredNode>(cs.Changes.Count);
        foreach (var change in cs.Changes)
        {
            changes.Add(Single(change.ChangeName, ExportChange(change)));
        }

        b.Add("changes", StructuredNode.Array(changes));

        if (cs.Rollbacks.Count == 1)
        {
            b.Add("rollback", ExportRollback(cs.Rollbacks[0]));
        }
        else if (cs.Rollbacks.Count > 1)
        {
            b.Add("rollbacks", StructuredNode.Array(cs.Rollbacks.Select(ExportRollback).ToList()));
        }

        if (cs.ModifySqlRules.Count > 0)
        {
            b.Add("modifySql", StructuredNode.Array(cs.ModifySqlRules.Select(ExportModifySqlRule).ToList()));
        }
    });

    public static StructuredNode ExportRollback(RollbackDefinition rb)
    {
        if (rb.IsExplicitEmpty)
        {
            return Obj(b => b.Add("isExplicitEmpty", true));
        }

        if (!string.IsNullOrEmpty(rb.ChangeSetId))
        {
            return Obj(b =>
            {
                b.Add("changeSetId", rb.ChangeSetId);
                b.Add("changeSetAuthor", rb.ChangeSetAuthor);
                b.Add("changeSetPath", rb.ChangeSetPath);
            });
        }

        if (rb.Changes.Count > 0 && string.IsNullOrEmpty(rb.RawSql))
        {
            return StructuredNode.Array(rb.Changes.Select(c => Single(c.ChangeName, ExportChange(c))).ToList());
        }

        if (!string.IsNullOrEmpty(rb.RawSql) && rb.Changes.Count == 0 && rb.SplitStatements && rb.StripComments && string.IsNullOrEmpty(rb.EndDelimiter))
        {
            return StructuredNode.Scalar(rb.RawSql);
        }

        return Obj(b =>
        {
            b.Add("sql", rb.RawSql);
            b.Add("splitStatements", rb.SplitStatements, defaultValue: true);
            b.Add("stripComments", rb.StripComments, defaultValue: true);
            b.Add("endDelimiter", rb.EndDelimiter);
            if (rb.Changes.Count > 0)
            {
                b.Add("changes", StructuredNode.Array(rb.Changes.Select(c => Single(c.ChangeName, ExportChange(c))).ToList()));
            }
        });
    }

    public static StructuredNode ExportModifySqlRule(ModifySqlRule rule)
    {
        var opName = rule.Mode switch
        {
            ModifySqlMode.Append => "append",
            ModifySqlMode.Replace => "replace",
            ModifySqlMode.RegExpReplace => "regExpReplace",
            _ => "prepend"
        };

        return Obj(b =>
        {
            b.Add("dbms", rule.Dbms);
            b.Add("context", rule.Context);
            b.Add("labels", rule.Labels);
            b.Add("applyToRollback", rule.ApplyToRollback, defaultValue: false);
            b.Add(opName, Obj(op =>
            {
                op.Add("value", rule.Value);
                op.Add("replace", rule.Replace);
                op.Add("with", rule.With);
            }));
        });
    }

    public static StructuredNode ExportChange(ChangeBase change) => change switch
    {
        // Table changes (4)
        CreateTableChange c => Obj(b =>
        {
            b.Add("catalogName", c.CatalogName);
            b.Add("schemaName", c.SchemaName);
            b.Add("tableName", c.TableName);
            b.Add("tablespace", c.Tablespace);
            b.Add("remarks", c.Remarks);
            b.Add("ifNotExists", c.IfNotExists);
            b.Add("tableType", c.TableType);
            b.Add("columns", ExportColumns(c.Columns));
        }),
        DropTableChange c => Obj(b =>
        {
            b.Add("catalogName", c.CatalogName);
            b.Add("schemaName", c.SchemaName);
            b.Add("tableName", c.TableName);
            b.Add("cascadeConstraints", c.CascadeConstraints);
        }),
        RenameTableChange c => Obj(b =>
        {
            b.Add("catalogName", c.CatalogName);
            b.Add("schemaName", c.SchemaName);
            b.Add("oldTableName", c.OldTableName);
            b.Add("newTableName", c.NewTableName);
        }),
        SetTableRemarksChange c => Obj(b =>
        {
            b.Add("catalogName", c.CatalogName);
            b.Add("schemaName", c.SchemaName);
            b.Add("tableName", c.TableName);
            b.Add("remarks", c.Remarks);
        }),

        // Column changes (11)
        AddColumnChange c => Obj(b =>
        {
            b.Add("catalogName", c.CatalogName);
            b.Add("schemaName", c.SchemaName);
            b.Add("tableName", c.TableName);
            b.Add("columns", ExportColumns(c.Columns));
        }),
        DropColumnChange c => Obj(b =>
        {
            b.Add("catalogName", c.CatalogName);
            b.Add("schemaName", c.SchemaName);
            b.Add("tableName", c.TableName);
            b.Add("columnName", c.ColumnName);
            if (c.Columns.Count > 0)
            {
                b.Add("columns", ExportColumns(c.Columns));
            }
        }),
        RenameColumnChange c => Obj(b =>
        {
            b.Add("catalogName", c.CatalogName);
            b.Add("schemaName", c.SchemaName);
            b.Add("tableName", c.TableName);
            b.Add("oldColumnName", c.OldColumnName);
            b.Add("newColumnName", c.NewColumnName);
            b.Add("columnDataType", c.ColumnDataType);
            b.Add("remarks", c.Remarks);
        }),
        ModifyDataTypeChange c => Obj(b =>
        {
            b.Add("catalogName", c.CatalogName);
            b.Add("schemaName", c.SchemaName);
            b.Add("tableName", c.TableName);
            b.Add("columnName", c.ColumnName);
            b.Add("newDataType", c.NewDataType);
        }),
        AddAutoIncrementChange c => Obj(b =>
        {
            b.Add("catalogName", c.CatalogName);
            b.Add("schemaName", c.SchemaName);
            b.Add("tableName", c.TableName);
            b.Add("columnName", c.ColumnName);
            b.Add("columnDataType", c.ColumnDataType);
            b.Add("startWith", c.StartWith);
            b.Add("incrementBy", c.IncrementBy);
            b.Add("generationType", c.GenerationType);
            b.Add("defaultOnNull", c.DefaultOnNull);
        }),
        AddDefaultValueChange c => Obj(b =>
        {
            b.Add("catalogName", c.CatalogName);
            b.Add("schemaName", c.SchemaName);
            b.Add("tableName", c.TableName);
            b.Add("columnName", c.ColumnName);
            b.Add("columnDataType", c.ColumnDataType);
            b.Add("defaultValue", c.DefaultValue);
            b.Add("defaultValueNumeric", c.DefaultValueNumeric);
            b.Add("defaultValueBoolean", c.DefaultValueBoolean);
            b.Add("defaultValueDate", c.DefaultValueDate);
            b.Add("defaultValueComputed", c.DefaultValueComputed);
            b.Add("defaultValueSequenceNext", c.DefaultValueSequenceNext);
            b.Add("defaultValueConstraintName", c.DefaultValueConstraintName);
        }),
        DropDefaultValueChange c => Obj(b =>
        {
            b.Add("catalogName", c.CatalogName);
            b.Add("schemaName", c.SchemaName);
            b.Add("tableName", c.TableName);
            b.Add("columnName", c.ColumnName);
            b.Add("columnDataType", c.ColumnDataType);
        }),
        AddNotNullConstraintChange c => Obj(b =>
        {
            b.Add("catalogName", c.CatalogName);
            b.Add("schemaName", c.SchemaName);
            b.Add("tableName", c.TableName);
            b.Add("columnName", c.ColumnName);
            b.Add("columnDataType", c.ColumnDataType);
            b.Add("defaultNullValue", c.DefaultNullValue);
            b.Add("constraintName", c.ConstraintName);
            b.Add("validate", c.Validate);
        }),
        DropNotNullConstraintChange c => Obj(b =>
        {
            b.Add("catalogName", c.CatalogName);
            b.Add("schemaName", c.SchemaName);
            b.Add("tableName", c.TableName);
            b.Add("columnName", c.ColumnName);
            b.Add("columnDataType", c.ColumnDataType);
            b.Add("constraintName", c.ConstraintName);
        }),
        SetColumnRemarksChange c => Obj(b =>
        {
            b.Add("catalogName", c.CatalogName);
            b.Add("schemaName", c.SchemaName);
            b.Add("tableName", c.TableName);
            b.Add("columnName", c.ColumnName);
            b.Add("columnDataType", c.ColumnDataType);
            b.Add("remarks", c.Remarks);
        }),
        MergeColumnsChange c => Obj(b =>
        {
            b.Add("catalogName", c.CatalogName);
            b.Add("schemaName", c.SchemaName);
            b.Add("tableName", c.TableName);
            b.Add("column1Name", c.Column1Name);
            b.Add("joinString", c.JoinString);
            b.Add("column2Name", c.Column2Name);
            b.Add("finalColumnName", c.FinalColumnName);
            b.Add("finalColumnType", c.FinalColumnType);
        }),

        // Constraint changes (9)
        AddPrimaryKeyChange c => Obj(b =>
        {
            b.Add("catalogName", c.CatalogName);
            b.Add("schemaName", c.SchemaName);
            b.Add("tableName", c.TableName);
            b.Add("columnNames", c.ColumnNames);
            b.Add("constraintName", c.ConstraintName);
            b.Add("tablespace", c.Tablespace);
            b.Add("clustered", c.Clustered);
            b.Add("forIndexName", c.ForIndexName);
            b.Add("forIndexSchemaName", c.ForIndexSchemaName);
            b.Add("forIndexCatalogName", c.ForIndexCatalogName);
            b.Add("validate", c.Validate);
        }),
        DropPrimaryKeyChange c => Obj(b =>
        {
            b.Add("catalogName", c.CatalogName);
            b.Add("schemaName", c.SchemaName);
            b.Add("tableName", c.TableName);
            b.Add("constraintName", c.ConstraintName);
            b.Add("dropIndex", c.DropIndex);
        }),
        AddForeignKeyConstraintChange c => Obj(b =>
        {
            b.Add("baseTableCatalogName", c.BaseTableCatalogName);
            b.Add("baseTableSchemaName", c.BaseTableSchemaName);
            b.Add("baseTableName", c.BaseTableName);
            b.Add("baseColumnNames", c.BaseColumnNames);
            b.Add("constraintName", c.ConstraintName);
            b.Add("referencedTableCatalogName", c.ReferencedTableCatalogName);
            b.Add("referencedTableSchemaName", c.ReferencedTableSchemaName);
            b.Add("referencedTableName", c.ReferencedTableName);
            b.Add("referencedColumnNames", c.ReferencedColumnNames);
            b.Add("deferrable", c.Deferrable);
            b.Add("initiallyDeferred", c.InitiallyDeferred);
            b.Add("onDelete", c.OnDelete);
            b.Add("onUpdate", c.OnUpdate);
            b.Add("validate", c.Validate);
        }),
        DropForeignKeyConstraintChange c => Obj(b =>
        {
            b.Add("baseTableCatalogName", c.BaseTableCatalogName);
            b.Add("baseTableSchemaName", c.BaseTableSchemaName);
            b.Add("baseTableName", c.BaseTableName);
            b.Add("constraintName", c.ConstraintName);
        }),
        DropAllForeignKeyConstraintsChange c => Obj(b =>
        {
            b.Add("baseTableCatalogName", c.BaseTableCatalogName);
            b.Add("baseTableSchemaName", c.BaseTableSchemaName);
            b.Add("baseTableName", c.BaseTableName);
        }),
        AddUniqueConstraintChange c => Obj(b =>
        {
            b.Add("catalogName", c.CatalogName);
            b.Add("schemaName", c.SchemaName);
            b.Add("tableName", c.TableName);
            b.Add("columnNames", c.ColumnNames);
            b.Add("constraintName", c.ConstraintName);
            b.Add("tablespace", c.Tablespace);
            b.Add("deferrable", c.Deferrable);
            b.Add("initiallyDeferred", c.InitiallyDeferred);
            b.Add("disabled", c.Disabled);
            b.Add("clustered", c.Clustered);
            b.Add("forIndexName", c.ForIndexName);
            b.Add("forIndexSchemaName", c.ForIndexSchemaName);
            b.Add("forIndexCatalogName", c.ForIndexCatalogName);
            b.Add("validate", c.Validate);
        }),
        DropUniqueConstraintChange c => Obj(b =>
        {
            b.Add("catalogName", c.CatalogName);
            b.Add("schemaName", c.SchemaName);
            b.Add("tableName", c.TableName);
            b.Add("constraintName", c.ConstraintName);
            b.Add("uniqueColumns", c.UniqueColumns);
        }),
        AddCheckConstraintChange c => Obj(b =>
        {
            b.Add("catalogName", c.CatalogName);
            b.Add("schemaName", c.SchemaName);
            b.Add("tableName", c.TableName);
            b.Add("constraintName", c.ConstraintName);
            b.Add("constraintBody", c.ConstraintBody);
            b.Add("validate", c.Validate);
            b.Add("disabled", c.Disabled);
        }),
        DropCheckConstraintChange c => Obj(b =>
        {
            b.Add("catalogName", c.CatalogName);
            b.Add("schemaName", c.SchemaName);
            b.Add("tableName", c.TableName);
            b.Add("constraintName", c.ConstraintName);
        }),

        // Index / View / Sequence changes (9)
        CreateIndexChange c => Obj(b =>
        {
            b.Add("catalogName", c.CatalogName);
            b.Add("schemaName", c.SchemaName);
            b.Add("tableName", c.TableName);
            b.Add("indexName", c.IndexName);
            b.Add("tablespace", c.Tablespace);
            b.Add("unique", c.Unique);
            b.Add("clustered", c.Clustered);
            b.Add("associatedWith", c.AssociatedWith);
            b.Add("columns", ExportColumns(c.Columns));
        }),
        DropIndexChange c => Obj(b =>
        {
            b.Add("catalogName", c.CatalogName);
            b.Add("schemaName", c.SchemaName);
            b.Add("tableName", c.TableName);
            b.Add("indexName", c.IndexName);
            b.Add("associatedWith", c.AssociatedWith);
        }),
        CreateViewChange c => Obj(b =>
        {
            b.Add("catalogName", c.CatalogName);
            b.Add("schemaName", c.SchemaName);
            b.Add("viewName", c.ViewName);
            b.Add("selectQuery", c.SelectQuery);
            b.Add("replaceIfExists", c.ReplaceIfExists);
            b.Add("fullDefinition", c.FullDefinition);
            b.Add("path", c.Path);
            b.Add("relativeToChangelogFile", c.RelativeToChangelogFile);
            b.Add("encoding", c.Encoding);
            b.Add("remarks", c.Remarks);
        }),
        DropViewChange c => Obj(b =>
        {
            b.Add("catalogName", c.CatalogName);
            b.Add("schemaName", c.SchemaName);
            b.Add("viewName", c.ViewName);
            b.Add("ifExists", c.IfExists);
        }),
        RenameViewChange c => Obj(b =>
        {
            b.Add("catalogName", c.CatalogName);
            b.Add("schemaName", c.SchemaName);
            b.Add("oldViewName", c.OldViewName);
            b.Add("newViewName", c.NewViewName);
        }),
        CreateSequenceChange c => Obj(b =>
        {
            b.Add("catalogName", c.CatalogName);
            b.Add("schemaName", c.SchemaName);
            b.Add("sequenceName", c.SequenceName);
            b.Add("startValue", c.StartValue);
            b.Add("incrementBy", c.IncrementBy);
            b.Add("minValue", c.MinValue);
            b.Add("maxValue", c.MaxValue);
            b.Add("ordered", c.Ordered);
            b.Add("cycle", c.Cycle);
            b.Add("cacheSize", c.CacheSize);
            b.Add("dataType", c.DataType);
        }),
        DropSequenceChange c => Obj(b =>
        {
            b.Add("catalogName", c.CatalogName);
            b.Add("schemaName", c.SchemaName);
            b.Add("sequenceName", c.SequenceName);
        }),
        AlterSequenceChange c => Obj(b =>
        {
            b.Add("catalogName", c.CatalogName);
            b.Add("schemaName", c.SchemaName);
            b.Add("sequenceName", c.SequenceName);
            b.Add("incrementBy", c.IncrementBy);
            b.Add("minValue", c.MinValue);
            b.Add("maxValue", c.MaxValue);
            b.Add("ordered", c.Ordered);
            b.Add("cycle", c.Cycle);
            b.Add("cacheSize", c.CacheSize);
            b.Add("restartWith", c.RestartWith);
        }),
        RenameSequenceChange c => Obj(b =>
        {
            b.Add("catalogName", c.CatalogName);
            b.Add("schemaName", c.SchemaName);
            b.Add("oldSequenceName", c.OldSequenceName);
            b.Add("newSequenceName", c.NewSequenceName);
        }),

        // Stored logic changes (10)
        CreateProcedureChange c => Obj(b =>
        {
            b.Add("catalogName", c.CatalogName);
            b.Add("schemaName", c.SchemaName);
            b.Add("procedureName", c.ProcedureName);
            b.Add("procedureText", c.ProcedureText);
            b.Add("path", c.Path);
            b.Add("relativeToChangelogFile", c.RelativeToChangelogFile);
            b.Add("encoding", c.Encoding);
            b.Add("dbms", c.Dbms);
            b.Add("comments", c.Comments);
            b.Add("replaceIfExists", c.ReplaceIfExists);
        }),
        DropProcedureChange c => Obj(b =>
        {
            b.Add("catalogName", c.CatalogName);
            b.Add("schemaName", c.SchemaName);
            b.Add("procedureName", c.ProcedureName);
        }),
        CreateTriggerChange c => Obj(b =>
        {
            b.Add("catalogName", c.CatalogName);
            b.Add("schemaName", c.SchemaName);
            b.Add("triggerName", c.TriggerName);
            b.Add("tableName", c.TableName);
            b.Add("triggerBody", c.TriggerBody);
            b.Add("path", c.Path);
            b.Add("relativeToChangelogFile", c.RelativeToChangelogFile);
            b.Add("encoding", c.Encoding);
            b.Add("dbms", c.Dbms);
            b.Add("replaceIfExists", c.ReplaceIfExists);
            b.Add("disabled", c.Disabled);
        }),
        DropTriggerChange c => Obj(b =>
        {
            b.Add("catalogName", c.CatalogName);
            b.Add("schemaName", c.SchemaName);
            b.Add("triggerName", c.TriggerName);
            b.Add("tableName", c.TableName);
        }),
        CreateFunctionChange c => Obj(b =>
        {
            b.Add("catalogName", c.CatalogName);
            b.Add("schemaName", c.SchemaName);
            b.Add("functionName", c.FunctionName);
            b.Add("functionBody", c.FunctionBody);
            b.Add("path", c.Path);
            b.Add("relativeToChangelogFile", c.RelativeToChangelogFile);
            b.Add("encoding", c.Encoding);
            b.Add("dbms", c.Dbms);
            b.Add("replaceIfExists", c.ReplaceIfExists);
        }),
        DropFunctionChange c => Obj(b =>
        {
            b.Add("catalogName", c.CatalogName);
            b.Add("schemaName", c.SchemaName);
            b.Add("functionName", c.FunctionName);
        }),
        CreatePackageChange c => Obj(b =>
        {
            b.Add("catalogName", c.CatalogName);
            b.Add("schemaName", c.SchemaName);
            b.Add("packageName", c.PackageName);
            b.Add("packageText", c.PackageText);
            b.Add("path", c.Path);
            b.Add("relativeToChangelogFile", c.RelativeToChangelogFile);
            b.Add("encoding", c.Encoding);
            b.Add("dbms", c.Dbms);
            b.Add("replaceIfExists", c.ReplaceIfExists);
        }),
        CreatePackageBodyChange c => Obj(b =>
        {
            b.Add("catalogName", c.CatalogName);
            b.Add("schemaName", c.SchemaName);
            b.Add("packageName", c.PackageName);
            b.Add("packageBodyText", c.PackageBodyText);
            b.Add("path", c.Path);
            b.Add("relativeToChangelogFile", c.RelativeToChangelogFile);
            b.Add("encoding", c.Encoding);
            b.Add("dbms", c.Dbms);
            b.Add("replaceIfExists", c.ReplaceIfExists);
        }),
        DropPackageChange c => Obj(b =>
        {
            b.Add("catalogName", c.CatalogName);
            b.Add("schemaName", c.SchemaName);
            b.Add("packageName", c.PackageName);
        }),
        DropPackageBodyChange c => Obj(b =>
        {
            b.Add("catalogName", c.CatalogName);
            b.Add("schemaName", c.SchemaName);
            b.Add("packageName", c.PackageName);
        }),

        // Data and misc changes (14)
        InsertChange c => Obj(b =>
        {
            b.Add("catalogName", c.CatalogName);
            b.Add("schemaName", c.SchemaName);
            b.Add("tableName", c.TableName);
            b.Add("dbms", c.Dbms);
            b.Add("columns", ExportColumns(c.Columns));
        }),
        UpdateChange c => Obj(b =>
        {
            b.Add("catalogName", c.CatalogName);
            b.Add("schemaName", c.SchemaName);
            b.Add("tableName", c.TableName);
            b.Add("where", c.Where);
            b.Add("columns", ExportColumns(c.Columns));
            if (c.WhereParams.Count > 0)
            {
                b.Add("whereParams", ExportWhereParams(c.WhereParams));
            }
        }),
        DeleteChange c => Obj(b =>
        {
            b.Add("catalogName", c.CatalogName);
            b.Add("schemaName", c.SchemaName);
            b.Add("tableName", c.TableName);
            b.Add("where", c.Where);
            if (c.WhereParams.Count > 0)
            {
                b.Add("whereParams", ExportWhereParams(c.WhereParams));
            }
        }),
        LoadUpdateDataChange c => Obj(b =>
        {
            ExportLoadDataFields(b, c);
            b.Add("primaryKey", c.PrimaryKey);
            b.Add("onlyUpdate", c.OnlyUpdate, defaultValue: false);
        }),
        LoadDataChange c => Obj(b => ExportLoadDataFields(b, c)),
        SqlChange c => Obj(b =>
        {
            b.Add("sql", c.Sql);
            b.Add("dbms", c.Dbms);
            b.Add("splitStatements", c.SplitStatements, defaultValue: true);
            b.Add("stripComments", c.StripComments, defaultValue: false);
            b.Add("endDelimiter", c.EndDelimiter);
            b.Add("comment", c.Comment);
        }),
        SqlFileChange c => Obj(b =>
        {
            b.Add("path", c.Path);
            b.Add("relativeToChangelogFile", c.RelativeToChangelogFile, defaultValue: false);
            b.Add("encoding", c.Encoding);
            b.Add("dbms", c.Dbms);
            b.Add("splitStatements", c.SplitStatements, defaultValue: true);
            b.Add("stripComments", c.StripComments, defaultValue: false);
            b.Add("endDelimiter", c.EndDelimiter);
        }),
        EmptyChange => Obj(static _ => { }),
        StopChange c => Obj(b => b.Add("message", c.Message)),
        OutputChange c => Obj(b =>
        {
            b.Add("message", c.Message);
            b.Add("target", c.Target);
        }),
        TagDatabaseChange c => Obj(b => b.Add("tag", c.Tag)),
        ExecuteCommandChange c => Obj(b =>
        {
            b.Add("executable", c.Executable);
            b.Add("os", c.Os);
            b.Add("timeout", c.Timeout);
            if (c.Args.Count > 0)
            {
                b.Add("args", StructuredNode.Array(c.Args.Select(static a => Single("arg", Obj(ab => ab.Add("value", a)))).ToList()));
            }
        }),
        CustomChange c => Obj(b =>
        {
            b.Add("className", c.ClassName);
            if (c.Params.Count > 0)
            {
                b.Add("params", StructuredNode.Array(c.Params.Select(static kv => Single("param", Obj(pb =>
                {
                    pb.Add("name", kv.Key);
                    pb.Add("value", kv.Value);
                }))).ToList()));
            }
        }),
        AddLookupTableChange c => Obj(b =>
        {
            b.Add("existingTableCatalogName", c.ExistingTableCatalogName);
            b.Add("existingTableSchemaName", c.ExistingTableSchemaName);
            b.Add("existingTableName", c.ExistingTableName);
            b.Add("existingColumnName", c.ExistingColumnName);
            b.Add("newTableCatalogName", c.NewTableCatalogName);
            b.Add("newTableSchemaName", c.NewTableSchemaName);
            b.Add("newTableName", c.NewTableName);
            b.Add("newColumnName", c.NewColumnName);
            b.Add("newColumnDataType", c.NewColumnDataType);
            b.Add("constraintName", c.ConstraintName);
        }),
        _ => throw new NotSupportedException($"Unsupported change type: '{change.ChangeName}'.")
    };

    private static void ExportLoadDataFields(ObjectBuilder b, LoadDataChange c)
    {
        b.Add("catalogName", c.CatalogName);
        b.Add("schemaName", c.SchemaName);
        b.Add("tableName", c.TableName);
        b.Add("file", c.File);
        b.Add("relativeToChangelogFile", c.RelativeToChangelogFile, defaultValue: false);
        b.Add("encoding", c.Encoding);
        if (c.Separator != ",")
        {
            b.Add("separator", c.Separator);
        }

        if (c.QuoteChar != "\"")
        {
            b.Add("quoteChar", c.QuoteChar);
        }

        if (c.CommentLineStartsWith != "#")
        {
            b.Add("commentLineStartsWith", c.CommentLineStartsWith ?? string.Empty);
        }

        b.Add("usePreparedStatements", c.UsePreparedStatements);
        if (c.Columns.Count > 0)
        {
            b.Add("columns", StructuredNode.Array(c.Columns.Select(static col => Single("column", Obj(cb =>
            {
                cb.Add("name", col.Name);
                cb.Add("header", col.Header);
                cb.Add("index", col.Index);
                cb.Add("type", col.Type?.ToString().ToUpperInvariant());
                cb.Add("defaultValue", col.DefaultValue);
                cb.Add("defaultValueNumeric", col.DefaultValueNumeric);
                cb.Add("defaultValueBoolean", col.DefaultValueBoolean);
                cb.Add("defaultValueDate", col.DefaultValueDate);
                cb.Add("defaultValueComputed", col.DefaultValueComputed);
                cb.Add("allowUpdate", col.AllowUpdate);
                cb.Add("nullPlaceholder", col.NullPlaceholder);
            }))).ToList()));
        }
    }

    private static StructuredNode ExportColumns(IReadOnlyList<ColumnConfig> columns)
    {
        return StructuredNode.Array(columns.Select(static col => Single("column", Obj(b =>
        {
            b.Add("name", col.Name);
            b.Add("type", col.Type);
            b.Add("value", col.Value);
            b.Add("valueNumeric", col.ValueNumeric);
            b.Add("valueBoolean", col.ValueBoolean);
            b.Add("valueDate", col.ValueDate);
            b.Add("valueComputed", col.ValueComputed);
            b.Add("valueSequenceNext", col.ValueSequenceNext);
            b.Add("valueSequenceCurrent", col.ValueSequenceCurrent);
            b.Add("valueBlobFile", col.ValueBlobFile);
            b.Add("valueClobFile", col.ValueClobFile);
            b.Add("defaultValue", col.DefaultValue);
            b.Add("defaultValueNumeric", col.DefaultValueNumeric);
            b.Add("defaultValueBoolean", col.DefaultValueBoolean);
            b.Add("defaultValueDate", col.DefaultValueDate);
            b.Add("defaultValueComputed", col.DefaultValueComputed);
            b.Add("defaultValueSequenceNext", col.DefaultValueSequenceNext);
            b.Add("defaultValueConstraintName", col.DefaultValueConstraintName);
            b.Add("autoIncrement", col.AutoIncrement);
            b.Add("startWith", col.StartWith);
            b.Add("incrementBy", col.IncrementBy);
            b.Add("generationType", col.GenerationType);
            b.Add("defaultOnNull", col.DefaultOnNull);
            b.Add("remarks", col.Remarks);
            b.Add("encoding", col.Encoding);
            b.Add("computed", col.Computed);
            b.Add("descending", col.Descending);
            if (col.Constraints is not null)
            {
                b.Add("constraints", ExportConstraints(col.Constraints));
            }

            b.Add("beforeColumn", col.BeforeColumn);
            b.Add("afterColumn", col.AfterColumn);
            b.Add("position", col.Position);
        }))).ToList());
    }

    private static StructuredNode ExportConstraints(ConstraintsConfig c) => Obj(b =>
    {
        b.Add("nullable", c.Nullable);
        b.Add("notNullConstraintName", c.NotNullConstraintName);
        b.Add("primaryKey", c.PrimaryKey);
        b.Add("primaryKeyName", c.PrimaryKeyName);
        b.Add("primaryKeyTablespace", c.PrimaryKeyTablespace);
        b.Add("unique", c.Unique);
        b.Add("uniqueConstraintName", c.UniqueConstraintName);
        b.Add("references", c.References);
        b.Add("referencedTableCatalogName", c.ReferencedTableCatalogName);
        b.Add("referencedTableSchemaName", c.ReferencedTableSchemaName);
        b.Add("referencedTableName", c.ReferencedTableName);
        b.Add("referencedColumnNames", c.ReferencedColumnNames);
        b.Add("foreignKeyName", c.ForeignKeyName);
        b.Add("deleteCascade", c.DeleteCascade);
        b.Add("deferrable", c.Deferrable);
        b.Add("initiallyDeferred", c.InitiallyDeferred);
        b.Add("checkConstraint", c.CheckConstraint);
        b.Add("validateNullable", c.ValidateNullable);
        b.Add("validateUnique", c.ValidateUnique);
        b.Add("validatePrimaryKey", c.ValidatePrimaryKey);
        b.Add("validateForeignKey", c.ValidateForeignKey);
    });

    private static StructuredNode ExportWhereParams(IReadOnlyList<ColumnConfig> whereParams)
    {
        return StructuredNode.Array(whereParams.Select(static p => Single("param", Obj(b =>
        {
            if (!string.IsNullOrEmpty(p.Name))
            {
                b.Add("name", p.Name);
            }

            b.Add("value", p.Value);
            b.Add("valueNumeric", p.ValueNumeric);
            b.Add("valueBoolean", p.ValueBoolean);
            b.Add("valueDate", p.ValueDate);
            b.Add("valueComputed", p.ValueComputed);
            b.Add("valueSequenceNext", p.ValueSequenceNext);
            b.Add("valueSequenceCurrent", p.ValueSequenceCurrent);
        }))).ToList());
    }

    private static StructuredNode Single(string key, StructuredNode value) =>
        StructuredNode.Object([new KeyValuePair<string, StructuredNode>(key, value)]);

    private static StructuredNode Obj(Action<ObjectBuilder> build)
    {
        var b = new ObjectBuilder();
        build(b);
        return b.Build();
    }
}
