using System.Collections.Frozen;
using DotSchema.Core.Changes;
using DotSchema.Core.Exceptions;
using DotSchema.Core.Expressions;
using DotSchema.Core.Model;
using DotSchema.Core.Preconditions;

namespace DotSchema.Parsers.Common;

internal static class ChangeModelMapper
{
    private enum ChangeLogEntryKey
    {
        LogicalFilePath,
        ObjectQuotingStrategy,
        Context,
        Labels,
        Property,
        Preconditions,
        Include,
        IncludeAll,
        ModifySql,
        ChangeSet
    }

    private enum ModifySqlKey
    {
        Skip,
        Prepend,
        Append,
        Replace,
        RegExpReplace
    }

    private static readonly FrozenDictionary<string, ChangeLogEntryKey> ChangeLogEntryKeys =
        new Dictionary<string, ChangeLogEntryKey>(StringComparer.OrdinalIgnoreCase)
        {
            ["logicalFilePath"] = ChangeLogEntryKey.LogicalFilePath,
            ["objectQuotingStrategy"] = ChangeLogEntryKey.ObjectQuotingStrategy,
            ["context"] = ChangeLogEntryKey.Context,
            ["contextFilter"] = ChangeLogEntryKey.Context,
            ["labels"] = ChangeLogEntryKey.Labels,
            ["property"] = ChangeLogEntryKey.Property,
            ["preconditions"] = ChangeLogEntryKey.Preconditions,
            ["include"] = ChangeLogEntryKey.Include,
            ["includeAll"] = ChangeLogEntryKey.IncludeAll,
            ["modifySql"] = ChangeLogEntryKey.ModifySql,
            ["changeSet"] = ChangeLogEntryKey.ChangeSet
        }.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);

    private static readonly FrozenDictionary<string, ModifySqlKey> ModifySqlKeys =
        new Dictionary<string, ModifySqlKey>(StringComparer.OrdinalIgnoreCase)
        {
            ["dbms"] = ModifySqlKey.Skip,
            ["context"] = ModifySqlKey.Skip,
            ["contextFilter"] = ModifySqlKey.Skip,
            ["labels"] = ModifySqlKey.Skip,
            ["applyToRollback"] = ModifySqlKey.Skip,
            ["prepend"] = ModifySqlKey.Prepend,
            ["append"] = ModifySqlKey.Append,
            ["replace"] = ModifySqlKey.Replace,
            ["regExpReplace"] = ModifySqlKey.RegExpReplace
        }.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);

    private static readonly FrozenDictionary<string, OnValidationFail> OnValidationFailMap =
        new Dictionary<string, OnValidationFail>(StringComparer.OrdinalIgnoreCase)
        {
            ["MARK_RAN"] = OnValidationFail.MarkRan,
            ["MARKRAN"] = OnValidationFail.MarkRan,
            ["HALT"] = OnValidationFail.Halt
        }.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);

    private static readonly FrozenDictionary<string, RunOrder> RunOrderMap =
        new Dictionary<string, RunOrder>(StringComparer.OrdinalIgnoreCase)
        {
            ["first"] = RunOrder.First,
            ["last"] = RunOrder.Last,
            ["default"] = RunOrder.Default
        }.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);

    private static readonly FrozenDictionary<string, ModifySqlMode> ModifySqlModeMap =
        new Dictionary<string, ModifySqlMode>(StringComparer.OrdinalIgnoreCase)
        {
            ["prepend"] = ModifySqlMode.Prepend,
            ["append"] = ModifySqlMode.Append,
            ["replace"] = ModifySqlMode.Replace,
            ["regExpReplace"] = ModifySqlMode.RegExpReplace,
            ["regexp_replace"] = ModifySqlMode.RegExpReplace
        }.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);

    private static readonly FrozenDictionary<string, LoadDataColumnType> LoadDataColumnTypeMap =
        new Dictionary<string, LoadDataColumnType>(StringComparer.OrdinalIgnoreCase)
        {
            ["NUMERIC"] = LoadDataColumnType.Numeric,
            ["NUMBER"] = LoadDataColumnType.Numeric,
            ["INT"] = LoadDataColumnType.Numeric,
            ["INTEGER"] = LoadDataColumnType.Numeric,
            ["BIGINT"] = LoadDataColumnType.Numeric,
            ["DECIMAL"] = LoadDataColumnType.Numeric,
            ["DOUBLE"] = LoadDataColumnType.Numeric,
            ["FLOAT"] = LoadDataColumnType.Numeric,
            ["DATE"] = LoadDataColumnType.Date,
            ["DATETIME"] = LoadDataColumnType.Date,
            ["TIMESTAMP"] = LoadDataColumnType.Date,
            ["TIME"] = LoadDataColumnType.Date,
            ["BOOLEAN"] = LoadDataColumnType.Boolean,
            ["BOOL"] = LoadDataColumnType.Boolean,
            ["COMPUTED"] = LoadDataColumnType.Computed,
            ["SEQUENCE"] = LoadDataColumnType.Sequence,
            ["BLOB"] = LoadDataColumnType.Blob,
            ["CLOB"] = LoadDataColumnType.Clob,
            ["UUID"] = LoadDataColumnType.Uuid,
            ["SKIP"] = LoadDataColumnType.Skip,
            ["STRING"] = LoadDataColumnType.String,
            ["VARCHAR"] = LoadDataColumnType.String,
            ["CHAR"] = LoadDataColumnType.String,
            ["TEXT"] = LoadDataColumnType.String
        }.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);

    private static readonly FrozenDictionary<string, Func<string, StructuredNode, string?, PropertySubstitutor?, ChangeBase>> ChangeParsers =
        new Dictionary<string, Func<string, StructuredNode, string?, PropertySubstitutor?, ChangeBase>>(StringComparer.OrdinalIgnoreCase)
        {
            // Table changes (4)
            ["createTable"] = static (changeName, node, filePath, props) => new CreateTableChange
            {
                CatalogName = node.GetString("catalogName", props),
                SchemaName = node.GetString("schemaName", props),
                TableName = node.GetRequiredString("tableName", changeName, filePath, props),
                Tablespace = node.GetString("tablespace", props),
                Remarks = node.GetString("remarks", props),
                IfNotExists = node.GetBool("ifNotExists", props),
                TableType = node.GetString("tableType", props),
                Columns = ParseColumns(node.GetProperty("columns"), filePath, props)
            },
            ["dropTable"] = static (changeName, node, filePath, props) => new DropTableChange
            {
                CatalogName = node.GetString("catalogName", props),
                SchemaName = node.GetString("schemaName", props),
                TableName = node.GetRequiredString("tableName", changeName, filePath, props),
                CascadeConstraints = node.GetBool("cascadeConstraints", props)
            },
            ["renameTable"] = static (changeName, node, filePath, props) => new RenameTableChange
            {
                CatalogName = node.GetString("catalogName", props),
                SchemaName = node.GetString("schemaName", props),
                OldTableName = node.GetRequiredString("oldTableName", changeName, filePath, props),
                NewTableName = node.GetRequiredString("newTableName", changeName, filePath, props)
            },
            ["setTableRemarks"] = static (changeName, node, filePath, props) => new SetTableRemarksChange
            {
                CatalogName = node.GetString("catalogName", props),
                SchemaName = node.GetString("schemaName", props),
                TableName = node.GetRequiredString("tableName", changeName, filePath, props),
                Remarks = node.GetString("remarks", props)
            },

            // Column changes (11)
            ["addColumn"] = static (changeName, node, filePath, props) => new AddColumnChange
            {
                CatalogName = node.GetString("catalogName", props),
                SchemaName = node.GetString("schemaName", props),
                TableName = node.GetRequiredString("tableName", changeName, filePath, props),
                Columns = ParseColumns(node.GetProperty("columns"), filePath, props)
            },
            ["dropColumn"] = static (changeName, node, filePath, props) => new DropColumnChange
            {
                CatalogName = node.GetString("catalogName", props),
                SchemaName = node.GetString("schemaName", props),
                TableName = node.GetRequiredString("tableName", changeName, filePath, props),
                ColumnName = node.GetString("columnName", props),
                Columns = ParseColumns(node.GetProperty("columns"), filePath, props)
            },
            ["renameColumn"] = static (changeName, node, filePath, props) => new RenameColumnChange
            {
                CatalogName = node.GetString("catalogName", props),
                SchemaName = node.GetString("schemaName", props),
                TableName = node.GetRequiredString("tableName", changeName, filePath, props),
                OldColumnName = node.GetRequiredString("oldColumnName", changeName, filePath, props),
                NewColumnName = node.GetRequiredString("newColumnName", changeName, filePath, props),
                ColumnDataType = node.GetString("columnDataType", props),
                Remarks = node.GetString("remarks", props)
            },
            ["modifyDataType"] = static (changeName, node, filePath, props) => new ModifyDataTypeChange
            {
                CatalogName = node.GetString("catalogName", props),
                SchemaName = node.GetString("schemaName", props),
                TableName = node.GetRequiredString("tableName", changeName, filePath, props),
                ColumnName = node.GetRequiredString("columnName", changeName, filePath, props),
                NewDataType = node.GetRequiredString("newDataType", changeName, filePath, props)
            },
            ["addAutoIncrement"] = static (changeName, node, filePath, props) => new AddAutoIncrementChange
            {
                CatalogName = node.GetString("catalogName", props),
                SchemaName = node.GetString("schemaName", props),
                TableName = node.GetRequiredString("tableName", changeName, filePath, props),
                ColumnName = node.GetRequiredString("columnName", changeName, filePath, props),
                ColumnDataType = node.GetString("columnDataType", props),
                StartWith = node.GetInt64("startWith", props),
                IncrementBy = node.GetInt64("incrementBy", props),
                GenerationType = node.GetString("generationType", props),
                DefaultOnNull = node.GetBool("defaultOnNull", props)
            },
            ["addDefaultValue"] = static (changeName, node, filePath, props) => new AddDefaultValueChange
            {
                CatalogName = node.GetString("catalogName", props),
                SchemaName = node.GetString("schemaName", props),
                TableName = node.GetRequiredString("tableName", changeName, filePath, props),
                ColumnName = node.GetRequiredString("columnName", changeName, filePath, props),
                ColumnDataType = node.GetString("columnDataType", props),
                DefaultValue = node.GetString("defaultValue", props),
                DefaultValueNumeric = node.GetString("defaultValueNumeric", props),
                DefaultValueBoolean = node.GetBool("defaultValueBoolean", props),
                DefaultValueDate = node.GetString("defaultValueDate", props),
                DefaultValueComputed = node.GetString("defaultValueComputed", props),
                DefaultValueSequenceNext = node.GetString("defaultValueSequenceNext", props),
                DefaultValueConstraintName = node.GetString("defaultValueConstraintName", props)
            },
            ["dropDefaultValue"] = static (changeName, node, filePath, props) => new DropDefaultValueChange
            {
                CatalogName = node.GetString("catalogName", props),
                SchemaName = node.GetString("schemaName", props),
                TableName = node.GetRequiredString("tableName", changeName, filePath, props),
                ColumnName = node.GetRequiredString("columnName", changeName, filePath, props),
                ColumnDataType = node.GetString("columnDataType", props)
            },
            ["addNotNullConstraint"] = static (changeName, node, filePath, props) => new AddNotNullConstraintChange
            {
                CatalogName = node.GetString("catalogName", props),
                SchemaName = node.GetString("schemaName", props),
                TableName = node.GetRequiredString("tableName", changeName, filePath, props),
                ColumnName = node.GetRequiredString("columnName", changeName, filePath, props),
                ColumnDataType = node.GetString("columnDataType", props),
                DefaultNullValue = node.GetString("defaultNullValue", props),
                ConstraintName = node.GetString("constraintName", props),
                Validate = node.GetBool("validate", props)
            },
            ["dropNotNullConstraint"] = static (changeName, node, filePath, props) => new DropNotNullConstraintChange
            {
                CatalogName = node.GetString("catalogName", props),
                SchemaName = node.GetString("schemaName", props),
                TableName = node.GetRequiredString("tableName", changeName, filePath, props),
                ColumnName = node.GetRequiredString("columnName", changeName, filePath, props),
                ColumnDataType = node.GetString("columnDataType", props),
                ConstraintName = node.GetString("constraintName", props)
            },
            ["setColumnRemarks"] = static (changeName, node, filePath, props) => new SetColumnRemarksChange
            {
                CatalogName = node.GetString("catalogName", props),
                SchemaName = node.GetString("schemaName", props),
                TableName = node.GetRequiredString("tableName", changeName, filePath, props),
                ColumnName = node.GetRequiredString("columnName", changeName, filePath, props),
                ColumnDataType = node.GetString("columnDataType", props),
                Remarks = node.GetString("remarks", props)
            },
            ["mergeColumns"] = static (changeName, node, filePath, props) => new MergeColumnsChange
            {
                CatalogName = node.GetString("catalogName", props),
                SchemaName = node.GetString("schemaName", props),
                TableName = node.GetRequiredString("tableName", changeName, filePath, props),
                Column1Name = node.GetRequiredString("column1Name", changeName, filePath, props),
                JoinString = node.GetString("joinString", props),
                Column2Name = node.GetRequiredString("column2Name", changeName, filePath, props),
                FinalColumnName = node.GetRequiredString("finalColumnName", changeName, filePath, props),
                FinalColumnType = node.GetRequiredString("finalColumnType", changeName, filePath, props)
            },

            // Constraint changes (9)
            ["addPrimaryKey"] = static (changeName, node, filePath, props) => new AddPrimaryKeyChange
            {
                CatalogName = node.GetString("catalogName", props),
                SchemaName = node.GetString("schemaName", props),
                TableName = node.GetRequiredString("tableName", changeName, filePath, props),
                ColumnNames = node.GetRequiredString("columnNames", changeName, filePath, props),
                ConstraintName = node.GetString("constraintName", props),
                Tablespace = node.GetString("tablespace", props),
                Clustered = node.GetBool("clustered", props),
                ForIndexName = node.GetString("forIndexName", props),
                ForIndexSchemaName = node.GetString("forIndexSchemaName", props),
                ForIndexCatalogName = node.GetString("forIndexCatalogName", props),
                Validate = node.GetBool("validate", props)
            },
            ["dropPrimaryKey"] = static (changeName, node, filePath, props) => new DropPrimaryKeyChange
            {
                CatalogName = node.GetString("catalogName", props),
                SchemaName = node.GetString("schemaName", props),
                TableName = node.GetRequiredString("tableName", changeName, filePath, props),
                ConstraintName = node.GetString("constraintName", props),
                DropIndex = node.GetBool("dropIndex", props)
            },
            ["addForeignKeyConstraint"] = static (changeName, node, filePath, props) => new AddForeignKeyConstraintChange
            {
                BaseTableCatalogName = node.GetString("baseTableCatalogName", props),
                BaseTableSchemaName = node.GetString("baseTableSchemaName", props),
                BaseTableName = node.GetRequiredString("baseTableName", changeName, filePath, props),
                BaseColumnNames = node.GetRequiredString("baseColumnNames", changeName, filePath, props),
                ConstraintName = node.GetRequiredString("constraintName", changeName, filePath, props),
                ReferencedTableCatalogName = node.GetString("referencedTableCatalogName", props),
                ReferencedTableSchemaName = node.GetString("referencedTableSchemaName", props),
                ReferencedTableName = node.GetRequiredString("referencedTableName", changeName, filePath, props),
                ReferencedColumnNames = node.GetRequiredString("referencedColumnNames", changeName, filePath, props),
                Deferrable = node.GetBool("deferrable", props),
                InitiallyDeferred = node.GetBool("initiallyDeferred", props),
                OnDelete = node.GetString("onDelete", props),
                OnUpdate = node.GetString("onUpdate", props),
                Validate = node.GetBool("validate", props)
            },
            ["dropForeignKeyConstraint"] = static (changeName, node, filePath, props) => new DropForeignKeyConstraintChange
            {
                BaseTableCatalogName = node.GetString("baseTableCatalogName", props),
                BaseTableSchemaName = node.GetString("baseTableSchemaName", props),
                BaseTableName = node.GetRequiredString("baseTableName", changeName, filePath, props),
                ConstraintName = node.GetRequiredString("constraintName", changeName, filePath, props)
            },
            ["dropAllForeignKeyConstraints"] = static (changeName, node, filePath, props) => new DropAllForeignKeyConstraintsChange
            {
                BaseTableCatalogName = node.GetString("baseTableCatalogName", props),
                BaseTableSchemaName = node.GetString("baseTableSchemaName", props),
                BaseTableName = node.GetRequiredString("baseTableName", changeName, filePath, props)
            },
            ["addUniqueConstraint"] = static (changeName, node, filePath, props) => new AddUniqueConstraintChange
            {
                CatalogName = node.GetString("catalogName", props),
                SchemaName = node.GetString("schemaName", props),
                TableName = node.GetRequiredString("tableName", changeName, filePath, props),
                ColumnNames = node.GetRequiredString("columnNames", changeName, filePath, props),
                ConstraintName = node.GetString("constraintName", props),
                Tablespace = node.GetString("tablespace", props),
                Deferrable = node.GetBool("deferrable", props),
                InitiallyDeferred = node.GetBool("initiallyDeferred", props),
                Disabled = node.GetBool("disabled", props),
                Clustered = node.GetBool("clustered", props),
                ForIndexName = node.GetString("forIndexName", props),
                ForIndexSchemaName = node.GetString("forIndexSchemaName", props),
                ForIndexCatalogName = node.GetString("forIndexCatalogName", props),
                Validate = node.GetBool("validate", props)
            },
            ["dropUniqueConstraint"] = static (changeName, node, filePath, props) => new DropUniqueConstraintChange
            {
                CatalogName = node.GetString("catalogName", props),
                SchemaName = node.GetString("schemaName", props),
                TableName = node.GetRequiredString("tableName", changeName, filePath, props),
                ConstraintName = node.GetRequiredString("constraintName", changeName, filePath, props),
                UniqueColumns = node.GetString("uniqueColumns", props)
            },
            ["addCheckConstraint"] = static (changeName, node, filePath, props) => new AddCheckConstraintChange
            {
                CatalogName = node.GetString("catalogName", props),
                SchemaName = node.GetString("schemaName", props),
                TableName = node.GetRequiredString("tableName", changeName, filePath, props),
                ConstraintName = node.GetRequiredString("constraintName", changeName, filePath, props),
                ConstraintBody = node.GetString("constraintBody", props) ?? node.GetString("text", props) ?? string.Empty,
                Validate = node.GetBool("validate", props),
                Disabled = node.GetBool("disabled", props)
            },
            ["dropCheckConstraint"] = static (changeName, node, filePath, props) => new DropCheckConstraintChange
            {
                CatalogName = node.GetString("catalogName", props),
                SchemaName = node.GetString("schemaName", props),
                TableName = node.GetRequiredString("tableName", changeName, filePath, props),
                ConstraintName = node.GetRequiredString("constraintName", changeName, filePath, props)
            },

            // Index / View / Sequence changes (9)
            ["createIndex"] = static (changeName, node, filePath, props) => new CreateIndexChange
            {
                CatalogName = node.GetString("catalogName", props),
                SchemaName = node.GetString("schemaName", props),
                TableName = node.GetRequiredString("tableName", changeName, filePath, props),
                IndexName = node.GetRequiredString("indexName", changeName, filePath, props),
                Tablespace = node.GetString("tablespace", props),
                Unique = node.GetBool("unique", props),
                Clustered = node.GetBool("clustered", props),
                AssociatedWith = node.GetString("associatedWith", props),
                Columns = ParseColumns(node.GetProperty("columns"), filePath, props)
            },
            ["dropIndex"] = static (changeName, node, filePath, props) => new DropIndexChange
            {
                CatalogName = node.GetString("catalogName", props),
                SchemaName = node.GetString("schemaName", props),
                TableName = node.GetString("tableName", props),
                IndexName = node.GetRequiredString("indexName", changeName, filePath, props),
                AssociatedWith = node.GetString("associatedWith", props)
            },
            ["createView"] = static (changeName, node, filePath, props) => new CreateViewChange
            {
                CatalogName = node.GetString("catalogName", props),
                SchemaName = node.GetString("schemaName", props),
                ViewName = node.GetRequiredString("viewName", changeName, filePath, props),
                SelectQuery = node.GetString("selectQuery", props) ?? node.GetString("text", props),
                ReplaceIfExists = node.GetBool("replaceIfExists", props),
                FullDefinition = node.GetBool("fullDefinition", props),
                Path = node.GetString("path", props),
                RelativeToChangelogFile = node.GetBool("relativeToChangelogFile", props),
                Encoding = node.GetString("encoding", props),
                Remarks = node.GetString("remarks", props)
            },
            ["dropView"] = static (changeName, node, filePath, props) => new DropViewChange
            {
                CatalogName = node.GetString("catalogName", props),
                SchemaName = node.GetString("schemaName", props),
                ViewName = node.GetRequiredString("viewName", changeName, filePath, props),
                IfExists = node.GetBool("ifExists", props)
            },
            ["renameView"] = static (changeName, node, filePath, props) => new RenameViewChange
            {
                CatalogName = node.GetString("catalogName", props),
                SchemaName = node.GetString("schemaName", props),
                OldViewName = node.GetRequiredString("oldViewName", changeName, filePath, props),
                NewViewName = node.GetRequiredString("newViewName", changeName, filePath, props)
            },
            ["createSequence"] = static (changeName, node, filePath, props) => new CreateSequenceChange
            {
                CatalogName = node.GetString("catalogName", props),
                SchemaName = node.GetString("schemaName", props),
                SequenceName = node.GetRequiredString("sequenceName", changeName, filePath, props),
                StartValue = node.GetInt64("startValue", props),
                IncrementBy = node.GetInt64("incrementBy", props),
                MinValue = node.GetInt64("minValue", props),
                MaxValue = node.GetInt64("maxValue", props),
                Ordered = node.GetBool("ordered", props),
                Cycle = node.GetBool("cycle", props),
                CacheSize = node.GetInt64("cacheSize", props),
                DataType = node.GetString("dataType", props)
            },
            ["dropSequence"] = static (changeName, node, filePath, props) => new DropSequenceChange
            {
                CatalogName = node.GetString("catalogName", props),
                SchemaName = node.GetString("schemaName", props),
                SequenceName = node.GetRequiredString("sequenceName", changeName, filePath, props)
            },
            ["alterSequence"] = static (changeName, node, filePath, props) => new AlterSequenceChange
            {
                CatalogName = node.GetString("catalogName", props),
                SchemaName = node.GetString("schemaName", props),
                SequenceName = node.GetRequiredString("sequenceName", changeName, filePath, props),
                IncrementBy = node.GetInt64("incrementBy", props),
                MinValue = node.GetInt64("minValue", props),
                MaxValue = node.GetInt64("maxValue", props),
                Ordered = node.GetBool("ordered", props),
                Cycle = node.GetBool("cycle", props),
                CacheSize = node.GetInt64("cacheSize", props),
                RestartWith = node.GetInt64("restartWith", props)
            },
            ["renameSequence"] = static (changeName, node, filePath, props) => new RenameSequenceChange
            {
                CatalogName = node.GetString("catalogName", props),
                SchemaName = node.GetString("schemaName", props),
                OldSequenceName = node.GetRequiredString("oldSequenceName", changeName, filePath, props),
                NewSequenceName = node.GetRequiredString("newSequenceName", changeName, filePath, props)
            },

            // Stored logic changes (10)
            ["createProcedure"] = static (changeName, node, filePath, props) => new CreateProcedureChange
            {
                CatalogName = node.GetString("catalogName", props),
                SchemaName = node.GetString("schemaName", props),
                ProcedureName = node.GetString("procedureName", props),
                ProcedureText = node.GetString("procedureText", props) ?? node.GetString("text", props),
                Path = node.GetString("path", props),
                RelativeToChangelogFile = node.GetBool("relativeToChangelogFile", props),
                Encoding = node.GetString("encoding", props),
                Dbms = node.GetString("dbms", props),
                Comments = node.GetString("comments", props),
                ReplaceIfExists = node.GetBool("replaceIfExists", props)
            },
            ["dropProcedure"] = static (changeName, node, filePath, props) => new DropProcedureChange
            {
                CatalogName = node.GetString("catalogName", props),
                SchemaName = node.GetString("schemaName", props),
                ProcedureName = node.GetRequiredString("procedureName", changeName, filePath, props)
            },
            ["createTrigger"] = static (changeName, node, filePath, props) => new CreateTriggerChange
            {
                CatalogName = node.GetString("catalogName", props),
                SchemaName = node.GetString("schemaName", props),
                TriggerName = node.GetRequiredString("triggerName", changeName, filePath, props),
                TableName = node.GetString("tableName", props),
                TriggerBody = node.GetString("triggerBody", props) ?? node.GetString("text", props),
                Path = node.GetString("path", props),
                RelativeToChangelogFile = node.GetBool("relativeToChangelogFile", props),
                Encoding = node.GetString("encoding", props),
                Dbms = node.GetString("dbms", props),
                ReplaceIfExists = node.GetBool("replaceIfExists", props),
                Disabled = node.GetBool("disabled", props)
            },
            ["dropTrigger"] = static (changeName, node, filePath, props) => new DropTriggerChange
            {
                CatalogName = node.GetString("catalogName", props),
                SchemaName = node.GetString("schemaName", props),
                TriggerName = node.GetRequiredString("triggerName", changeName, filePath, props),
                TableName = node.GetString("tableName", props)
            },
            ["createFunction"] = static (changeName, node, filePath, props) => new CreateFunctionChange
            {
                CatalogName = node.GetString("catalogName", props),
                SchemaName = node.GetString("schemaName", props),
                FunctionName = node.GetRequiredString("functionName", changeName, filePath, props),
                FunctionBody = node.GetString("functionBody", props) ?? node.GetString("text", props),
                Path = node.GetString("path", props),
                RelativeToChangelogFile = node.GetBool("relativeToChangelogFile", props),
                Encoding = node.GetString("encoding", props),
                Dbms = node.GetString("dbms", props),
                ReplaceIfExists = node.GetBool("replaceIfExists", props)
            },
            ["dropFunction"] = static (changeName, node, filePath, props) => new DropFunctionChange
            {
                CatalogName = node.GetString("catalogName", props),
                SchemaName = node.GetString("schemaName", props),
                FunctionName = node.GetRequiredString("functionName", changeName, filePath, props)
            },
            ["createPackage"] = static (changeName, node, filePath, props) => new CreatePackageChange
            {
                CatalogName = node.GetString("catalogName", props),
                SchemaName = node.GetString("schemaName", props),
                PackageName = node.GetRequiredString("packageName", changeName, filePath, props),
                PackageText = node.GetString("packageText", props) ?? node.GetString("text", props),
                Path = node.GetString("path", props),
                RelativeToChangelogFile = node.GetBool("relativeToChangelogFile", props),
                Encoding = node.GetString("encoding", props),
                Dbms = node.GetString("dbms", props),
                ReplaceIfExists = node.GetBool("replaceIfExists", props)
            },
            ["createPackageBody"] = static (changeName, node, filePath, props) => new CreatePackageBodyChange
            {
                CatalogName = node.GetString("catalogName", props),
                SchemaName = node.GetString("schemaName", props),
                PackageName = node.GetRequiredString("packageName", changeName, filePath, props),
                PackageBodyText = node.GetString("packageBodyText", props) ?? node.GetString("text", props),
                Path = node.GetString("path", props),
                RelativeToChangelogFile = node.GetBool("relativeToChangelogFile", props),
                Encoding = node.GetString("encoding", props),
                Dbms = node.GetString("dbms", props),
                ReplaceIfExists = node.GetBool("replaceIfExists", props)
            },
            ["dropPackage"] = static (changeName, node, filePath, props) => new DropPackageChange
            {
                CatalogName = node.GetString("catalogName", props),
                SchemaName = node.GetString("schemaName", props),
                PackageName = node.GetRequiredString("packageName", changeName, filePath, props)
            },
            ["dropPackageBody"] = static (changeName, node, filePath, props) => new DropPackageBodyChange
            {
                CatalogName = node.GetString("catalogName", props),
                SchemaName = node.GetString("schemaName", props),
                PackageName = node.GetRequiredString("packageName", changeName, filePath, props)
            },

            // Data and misc changes (14)
            ["insert"] = static (changeName, node, filePath, props) => new InsertChange
            {
                CatalogName = node.GetString("catalogName", props),
                SchemaName = node.GetString("schemaName", props),
                TableName = node.GetRequiredString("tableName", changeName, filePath, props),
                Dbms = node.GetString("dbms", props),
                Columns = ParseColumns(node.GetProperty("columns"), filePath, props)
            },
            ["update"] = static (changeName, node, filePath, props) => new UpdateChange
            {
                CatalogName = node.GetString("catalogName", props),
                SchemaName = node.GetString("schemaName", props),
                TableName = node.GetRequiredString("tableName", changeName, filePath, props),
                Where = node.GetString("where", props),
                Columns = ParseColumns(node.GetProperty("columns"), filePath, props),
                WhereParams = ParseWhereParams(node.GetProperty("whereParams"), filePath, props)
            },
            ["delete"] = static (changeName, node, filePath, props) => new DeleteChange
            {
                CatalogName = node.GetString("catalogName", props),
                SchemaName = node.GetString("schemaName", props),
                TableName = node.GetRequiredString("tableName", changeName, filePath, props),
                Where = node.GetString("where", props),
                WhereParams = ParseWhereParams(node.GetProperty("whereParams"), filePath, props)
            },
            ["loadData"] = static (changeName, node, filePath, props) => new LoadDataChange
            {
                CatalogName = node.GetString("catalogName", props),
                SchemaName = node.GetString("schemaName", props),
                TableName = node.GetRequiredString("tableName", changeName, filePath, props),
                File = node.GetRequiredString("file", changeName, filePath, props),
                RelativeToChangelogFile = node.GetBool("relativeToChangelogFile", false, props),
                Encoding = node.GetString("encoding", props),
                Separator = node.GetString("separator", props) ?? ",",
                QuoteChar = node.GetString("quoteChar", props) ?? "\"",
                CommentLineStartsWith = node.GetProperty("commentLineStartsWith") is not null
                    ? node.GetString("commentLineStartsWith", props)
                    : "#",
                UsePreparedStatements = node.GetBool("usePreparedStatements", props),
                Columns = ParseLoadDataColumns(node.GetProperty("columns"), props)
            },
            ["loadUpdateData"] = static (changeName, node, filePath, props) => new LoadUpdateDataChange
            {
                CatalogName = node.GetString("catalogName", props),
                SchemaName = node.GetString("schemaName", props),
                TableName = node.GetRequiredString("tableName", changeName, filePath, props),
                File = node.GetRequiredString("file", changeName, filePath, props),
                PrimaryKey = node.GetRequiredString("primaryKey", changeName, filePath, props),
                OnlyUpdate = node.GetBool("onlyUpdate", false, props),
                RelativeToChangelogFile = node.GetBool("relativeToChangelogFile", false, props),
                Encoding = node.GetString("encoding", props),
                Separator = node.GetString("separator", props) ?? ",",
                QuoteChar = node.GetString("quoteChar", props) ?? "\"",
                CommentLineStartsWith = node.GetProperty("commentLineStartsWith") is not null
                    ? node.GetString("commentLineStartsWith", props)
                    : "#",
                UsePreparedStatements = node.GetBool("usePreparedStatements", props),
                Columns = ParseLoadDataColumns(node.GetProperty("columns"), props)
            },
            ["sql"] = static (_, node, _, props) => new SqlChange
            {
                Sql = node.Kind == StructuredNodeKind.Scalar
                    ? (node.AsString(props) ?? string.Empty)
                    : (node.GetString("sql", props) ?? node.GetString("text", props) ?? string.Empty),
                Dbms = node.GetString("dbms", props),
                SplitStatements = node.GetBool("splitStatements", true, props),
                StripComments = node.GetBool("stripComments", false, props),
                EndDelimiter = node.GetString("endDelimiter", props),
                Comment = node.GetString("comment", props)
            },
            ["sqlFile"] = static (changeName, node, filePath, props) => new SqlFileChange
            {
                Path = node.GetRequiredString("path", changeName, filePath, props),
                RelativeToChangelogFile = node.GetBool("relativeToChangelogFile", false, props),
                Encoding = node.GetString("encoding", props),
                Dbms = node.GetString("dbms", props),
                SplitStatements = node.GetBool("splitStatements", true, props),
                StripComments = node.GetBool("stripComments", false, props),
                EndDelimiter = node.GetString("endDelimiter", props)
            },
            ["empty"] = static (_, _, _, _) => new EmptyChange(),
            ["stop"] = static (_, node, _, props) => new StopChange
            {
                Message = node.Kind == StructuredNodeKind.Scalar
                    ? node.AsString(props)
                    : (node.GetString("message", props) ?? node.GetString("text", props))
            },
            ["output"] = static (_, node, _, props) => new OutputChange
            {
                Message = node.Kind == StructuredNodeKind.Scalar
                    ? (node.AsString(props) ?? string.Empty)
                    : (node.GetString("message", props) ?? node.GetString("text", props) ?? string.Empty),
                Target = node.GetString("target", props)
            },
            ["tagDatabase"] = static (changeName, node, filePath, props) => new TagDatabaseChange
            {
                Tag = node.Kind == StructuredNodeKind.Scalar
                    ? (node.AsString(props) ?? string.Empty)
                    : node.GetRequiredString("tag", changeName, filePath, props)
            },
            ["executeCommand"] = static (changeName, node, filePath, props) => new ExecuteCommandChange
            {
                Executable = node.GetRequiredString("executable", changeName, filePath, props),
                Os = node.GetString("os", props),
                Timeout = node.GetString("timeout", props),
                Args = ParseArgs(node.GetProperty("args"), props)
            },
            ["customChange"] = static (changeName, node, filePath, props) => new CustomChange
            {
                ClassName = node.GetRequiredString("className", changeName, filePath, props) ?? string.Empty,
                Params = PreconditionModelCodec.ParseParams(node.GetProperty("params"), props)
            },
            ["addLookupTable"] = static (changeName, node, filePath, props) => new AddLookupTableChange
            {
                ExistingTableCatalogName = node.GetString("existingTableCatalogName", props),
                ExistingTableSchemaName = node.GetString("existingTableSchemaName", props),
                ExistingTableName = node.GetRequiredString("existingTableName", changeName, filePath, props),
                ExistingColumnName = node.GetRequiredString("existingColumnName", changeName, filePath, props),
                NewTableCatalogName = node.GetString("newTableCatalogName", props),
                NewTableSchemaName = node.GetString("newTableSchemaName", props),
                NewTableName = node.GetRequiredString("newTableName", changeName, filePath, props),
                NewColumnName = node.GetRequiredString("newColumnName", changeName, filePath, props),
                NewColumnDataType = node.GetString("newColumnDataType", props),
                ConstraintName = node.GetString("constraintName", props)
            }
        }.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);

    public static DatabaseChangeLog ParseChangeLog(StructuredNode root, string filePath, PropertySubstitutor? props)
    {
        var entriesNode = root.GetProperty("databaseChangeLog");
        if (entriesNode is null || entriesNode.Kind != StructuredNodeKind.Array || entriesNode.Items is null)
        {
            throw new ChangeLogParseException("Expected top-level 'databaseChangeLog' array.", filePath, root.LineNumber > 0 ? root.LineNumber : null);
        }

        string? logicalFilePath = null;
        ObjectQuotingStrategy? quotingStrategy = null;
        string? context = null;
        string? labels = null;
        PreconditionSet? preconditions = null;
        List<PropertyDefinition>? properties = null;
        var items = entriesNode.Items;
        var changeSets = new List<ChangeSet>(items.Count);
        List<IncludeDirective>? includes = null;
        List<IncludeAllDirective>? includeAlls = null;
        List<ModifySqlRule>? modifySqlRules = null;

        var count = items.Count;
        for (var i = 0; i < count; i++)
        {
            var entry = items[i];
            if (entry.Kind != StructuredNodeKind.Object || entry.Properties is null)
            {
                continue;
            }

            var entryProps = entry.Properties;
            var propCount = entryProps.Count;
            for (var j = 0; j < propCount; j++)
            {
                var kvp = entryProps[j];
                if (!ChangeLogEntryKeys.TryGetValue(kvp.Key, out var key))
                {
                    throw new ChangeLogParseException($"Unknown databaseChangeLog entry '{kvp.Key}'.", filePath, entry.LineNumber > 0 ? entry.LineNumber : null);
                }

                switch (key)
                {
                    case ChangeLogEntryKey.LogicalFilePath:
                        logicalFilePath = kvp.Value.AsString(props);
                        break;
                    case ChangeLogEntryKey.ObjectQuotingStrategy:
                        quotingStrategy = ExecTypeExtensions.ParseObjectQuotingStrategy(kvp.Value.AsString(props));
                        break;
                    case ChangeLogEntryKey.Context:
                        context = kvp.Value.AsString(props);
                        break;
                    case ChangeLogEntryKey.Labels:
                        labels = kvp.Value.AsString(props);
                        break;
                    case ChangeLogEntryKey.Property:
                        (properties ??= []).Add(ParseProperty(kvp.Value, props));
                        break;
                    case ChangeLogEntryKey.Preconditions:
                        preconditions = PreconditionModelCodec.ParseSet(kvp.Value, filePath, props);
                        break;
                    case ChangeLogEntryKey.Include:
                        (includes ??= []).Add(ParseInclude(kvp.Value, filePath, props));
                        break;
                    case ChangeLogEntryKey.IncludeAll:
                        (includeAlls ??= []).Add(ParseIncludeAll(kvp.Value, filePath, props));
                        break;
                    case ChangeLogEntryKey.ModifySql:
                        (modifySqlRules ??= []).AddRange(ParseModifySqlRules(kvp.Value, filePath, props));
                        break;
                    case ChangeLogEntryKey.ChangeSet:
                        changeSets.Add(ParseChangeSet(kvp.Value, filePath, logicalFilePath, props));
                        break;
                }
            }
        }

        return new DatabaseChangeLog
        {
            FilePath = filePath,
            PhysicalFilePath = filePath,
            LogicalFilePath = logicalFilePath,
            ObjectQuotingStrategy = quotingStrategy,
            Context = context,
            Labels = labels,
            Properties = properties ?? (IReadOnlyList<PropertyDefinition>)[],
            Preconditions = preconditions,
            ChangeSets = changeSets,
            Includes = includes ?? (IReadOnlyList<IncludeDirective>)[],
            IncludeAlls = includeAlls ?? (IReadOnlyList<IncludeAllDirective>)[],
            ModifySqlRules = modifySqlRules ?? (IReadOnlyList<ModifySqlRule>)[]
        };
    }

    public static PropertyDefinition ParseProperty(StructuredNode node, PropertySubstitutor? props) => new()
    {
        Name = node.GetString("name", props),
        Value = node.GetString("value", props),
        File = node.GetString("file", props),
        Dbms = node.GetString("dbms", props),
        Context = node.GetString("context", props) ?? node.GetString("contextFilter", props),
        Labels = node.GetString("labels", props),
        Global = node.GetBool("global", true, props)
    };

    public static IncludeDirective ParseInclude(StructuredNode node, string? filePath, PropertySubstitutor? props) => new()
    {
        File = node.GetRequiredString("file", "include", filePath, props),
        RelativeToChangelogFile = node.GetBool("relativeToChangelogFile", false, props),
        Context = node.GetString("contextFilter", props) ?? node.GetString("context", props),
        Labels = node.GetString("labels", props),
        Dbms = node.GetString("dbms", props),
        LogicalFilePath = node.GetString("logicalFilePath", props),
        ErrorIfMissing = node.GetBool("errorIfMissing", true, props)
    };

    public static IncludeAllDirective ParseIncludeAll(StructuredNode node, string? filePath, PropertySubstitutor? props) => new()
    {
        Path = node.GetRequiredString("path", "includeAll", filePath, props),
        RelativeToChangelogFile = node.GetBool("relativeToChangelogFile", false, props),
        Context = node.GetString("contextFilter", props) ?? node.GetString("context", props),
        Labels = node.GetString("labels", props),
        Dbms = node.GetString("dbms", props),
        ResourceFilter = node.GetString("resourceFilter", props),
        ResourceComparator = node.GetString("resourceComparator", props),
        EndsWithFilter = node.GetString("endsWithFilter", props),
        MinDepth = node.GetInt32("minDepth", props),
        MaxDepth = node.GetInt32("maxDepth", props),
        ErrorIfMissingOrEmpty = node.GetBool("errorIfMissingOrEmpty", true, props)
    };

    public static ChangeSet ParseChangeSet(StructuredNode node, string filePath, string? changeLogLogicalFilePath, PropertySubstitutor? props)
    {
        var id = node.GetRequiredString("id", "changeSet", filePath, props);
        var author = node.GetRequiredString("author", "changeSet", filePath, props);
        var logicalFilePath = node.GetString("logicalFilePath", props) ?? changeLogLogicalFilePath;

        List<string>? validCheckSums = null;
        var vcsNode = node.GetProperty("validCheckSum");
        if (vcsNode is not null)
        {
            validCheckSums = [];
            AddValidCheckSums(vcsNode, validCheckSums, props);
        }

        var vcsListNode = node.GetProperty("validCheckSums");
        if (vcsListNode is not null)
        {
            validCheckSums ??= [];
            AddValidCheckSums(vcsListNode, validCheckSums, props);
        }

        PreconditionSet? preconditions = null;
        var preNode = node.GetProperty("preConditions");
        if (preNode is not null)
        {
            preconditions = PreconditionModelCodec.ParseSet(preNode, filePath, props);
        }

        IReadOnlyList<ChangeBase> changes = [];
        var changesNode = node.GetProperty("changes");
        if (changesNode is not null && changesNode.Kind == StructuredNodeKind.Array && changesNode.Items is not null)
        {
            var changeItems = changesNode.Items;
            var changeCount = changeItems.Count;
            if (changeCount > 0)
            {
                var changeList = new List<ChangeBase>(changeCount);
                for (var i = 0; i < changeCount; i++)
                {
                    var item = changeItems[i];
                    if (item.Kind != StructuredNodeKind.Object || item.Properties is null)
                    {
                        continue;
                    }

                    var itemProps = item.Properties;
                    var itemPropCount = itemProps.Count;
                    for (var j = 0; j < itemPropCount; j++)
                    {
                        var kvp = itemProps[j];
                        changeList.Add(ParseChange(kvp.Key, kvp.Value, filePath, props));
                    }
                }

                changes = changeList;
            }
        }

        List<RollbackDefinition>? rollbacks = null;
        var rollbackNode = node.GetProperty("rollback");
        if (rollbackNode is not null)
        {
            rollbacks = [ParseRollback(rollbackNode, filePath, props)];
        }

        var rollbacksNode = node.GetProperty("rollbacks");
        if (rollbacksNode is not null && rollbacksNode.Kind == StructuredNodeKind.Array && rollbacksNode.Items is not null)
        {
            var rbItems = rollbacksNode.Items;
            rollbacks ??= new List<RollbackDefinition>(rbItems.Count);
            for (var i = 0; i < rbItems.Count; i++)
            {
                rollbacks.Add(ParseRollback(rbItems[i], filePath, props));
            }
        }

        List<ModifySqlRule>? modifySqlRules = null;
        var modSqlNode = node.GetProperty("modifySql");
        if (modSqlNode is not null)
        {
            modifySqlRules = ParseModifySqlRules(modSqlNode, filePath, props);
        }

        var oqsText = node.GetString("objectQuotingStrategy", props);
        ObjectQuotingStrategy? oqs = string.IsNullOrWhiteSpace(oqsText)
            ? null
            : ExecTypeExtensions.ParseObjectQuotingStrategy(oqsText);

        return new ChangeSet
        {
            Id = id,
            Author = author,
            FilePath = filePath,
            PhysicalFilePath = filePath,
            LogicalFilePath = logicalFilePath,
            Context = node.GetString("contextFilter", props) ?? node.GetString("context", props),
            Labels = node.GetString("labels", props),
            Dbms = node.GetString("dbms", props),
            Comment = node.GetString("comment", props),
            RunAlways = node.GetBool("runAlways", false, props),
            RunOnChange = node.GetBool("runOnChange", false, props),
            FailOnError = node.GetBool("failOnError", true, props),
            RunInTransaction = node.GetBool("runInTransaction", true, props),
            Ignore = node.GetBool("ignore", false, props),
            OnValidationFail = ParseOnValidationFail(node.GetString("onValidationFail", props)),
            RunOrder = ParseRunOrder(node.GetString("runOrder", props)),
            ObjectQuotingStrategy = oqs,
            Created = node.GetString("created", props),
            RunWith = node.GetString("runWith", props),
            ValidCheckSums = validCheckSums ?? (IReadOnlyList<string>)[],
            Preconditions = preconditions,
            Changes = changes,
            Rollbacks = rollbacks ?? (IReadOnlyList<RollbackDefinition>)[],
            ModifySqlRules = modifySqlRules ?? (IReadOnlyList<ModifySqlRule>)[]
        };
    }

    public static RollbackDefinition ParseRollback(StructuredNode node, string? filePath, PropertySubstitutor? props)
    {
        if (node.Kind == StructuredNodeKind.Null)
        {
            return new RollbackDefinition { IsExplicitEmpty = true };
        }

        if (node.Kind == StructuredNodeKind.Scalar)
        {
            var sql = node.AsString(props);
            if (string.IsNullOrEmpty(sql))
            {
                return new RollbackDefinition { IsExplicitEmpty = true };
            }

            return new RollbackDefinition { RawSql = sql };
        }

        if (node.Kind == StructuredNodeKind.Array && node.Items is not null)
        {
            var items = node.Items;
            if (items.Count == 0)
            {
                return new RollbackDefinition { IsExplicitEmpty = true };
            }

            List<ChangeBase>? changes = null;
            List<string>? sqlParts = null;
            for (var i = 0; i < items.Count; i++)
            {
                var item = items[i];
                if (item.Kind == StructuredNodeKind.Scalar)
                {
                    var text = item.AsString(props);
                    if (!string.IsNullOrEmpty(text))
                    {
                        (sqlParts ??= []).Add(text);
                    }
                }
                else if (item.Kind == StructuredNodeKind.Object && item.Properties is not null)
                {
                    var itemProps = item.Properties;
                    for (var j = 0; j < itemProps.Count; j++)
                    {
                        var kvp = itemProps[j];
                        (changes ??= []).Add(ParseChange(kvp.Key, kvp.Value, filePath, props));
                    }
                }
            }

            if (changes is null && sqlParts is not null)
            {
                return new RollbackDefinition { RawSql = string.Join('\n', sqlParts) };
            }

            return new RollbackDefinition
            {
                Changes = changes ?? (IReadOnlyList<ChangeBase>)[],
                RawSql = sqlParts is not null ? string.Join('\n', sqlParts) : null
            };
        }

        if (node.Kind == StructuredNodeKind.Object)
        {
            var isExplicitEmpty = node.GetBool("isExplicitEmpty", false, props);
            var csId = node.GetString("changeSetId", props);
            var csAuthor = node.GetString("changeSetAuthor", props);
            var csPath = node.GetString("changeSetPath", props);
            var rawSql = node.GetString("sql", props) ?? node.GetString("rawSql", props);
            var splitStatements = node.GetBool("splitStatements", true, props);
            var stripComments = node.GetBool("stripComments", true, props);
            var endDelimiter = node.GetString("endDelimiter", props);

            List<ChangeBase>? changes = null;
            var changesNode = node.GetProperty("changes");
            if (changesNode is not null && changesNode.Kind == StructuredNodeKind.Array && changesNode.Items is not null)
            {
                var changeItems = changesNode.Items;
                changes = new List<ChangeBase>(changeItems.Count);
                for (var i = 0; i < changeItems.Count; i++)
                {
                    var item = changeItems[i];
                    if (item.Kind != StructuredNodeKind.Object || item.Properties is null)
                    {
                        continue;
                    }

                    var itemProps = item.Properties;
                    for (var j = 0; j < itemProps.Count; j++)
                    {
                        var kvp = itemProps[j];
                        changes.Add(ParseChange(kvp.Key, kvp.Value, filePath, props));
                    }
                }
            }

            // Also support direct change entry object (e.g., rollback: { dropTable: { tableName: ... } })
            if ((changes is null || changes.Count == 0) && string.IsNullOrEmpty(csId) && rawSql is null && node.Properties is not null)
            {
                var nodeProps = node.Properties;
                for (var j = 0; j < nodeProps.Count; j++)
                {
                    var kvp = nodeProps[j];
                    if (kvp.Key.Equals("splitStatements", StringComparison.OrdinalIgnoreCase) ||
                        kvp.Key.Equals("stripComments", StringComparison.OrdinalIgnoreCase) ||
                        kvp.Key.Equals("endDelimiter", StringComparison.OrdinalIgnoreCase) ||
                        kvp.Key.Equals("isExplicitEmpty", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    (changes ??= []).Add(ParseChange(kvp.Key, kvp.Value, filePath, props));
                }
            }

            if (isExplicitEmpty || ((changes is null || changes.Count == 0) && string.IsNullOrEmpty(csId) && string.IsNullOrEmpty(rawSql)))
            {
                return new RollbackDefinition
                {
                    IsExplicitEmpty = true,
                    SplitStatements = splitStatements,
                    StripComments = stripComments,
                    EndDelimiter = endDelimiter
                };
            }

            return new RollbackDefinition
            {
                Changes = changes ?? (IReadOnlyList<ChangeBase>)[],
                RawSql = rawSql,
                SplitStatements = splitStatements,
                StripComments = stripComments,
                EndDelimiter = endDelimiter,
                ChangeSetId = csId,
                ChangeSetAuthor = csAuthor,
                ChangeSetPath = csPath
            };
        }

        return new RollbackDefinition { IsExplicitEmpty = true };
    }

    public static List<ModifySqlRule> ParseModifySqlRules(StructuredNode node, string? filePath, PropertySubstitutor? props)
    {
        var rules = new List<ModifySqlRule>();
        if (node.Kind == StructuredNodeKind.Array && node.Items is not null)
        {
            var items = node.Items;
            for (var i = 0; i < items.Count; i++)
            {
                rules.AddRange(ParseModifySqlRules(items[i], filePath, props));
            }

            return rules;
        }

        if (node.Kind != StructuredNodeKind.Object || node.Properties is null)
        {
            return rules;
        }

        // Check if this is an explicit flat rule object (has "mode")
        var modeText = node.GetString("mode", props);
        if (!string.IsNullOrEmpty(modeText))
        {
            rules.Add(new ModifySqlRule
            {
                Mode = ParseModifySqlMode(modeText),
                Value = node.GetString("value", props),
                Replace = node.GetString("replace", props),
                With = node.GetString("with", props),
                Dbms = node.GetString("dbms", props),
                Context = node.GetString("context", props) ?? node.GetString("contextFilter", props),
                Labels = node.GetString("labels", props),
                ApplyToRollback = node.GetBool("applyToRollback", false, props)
            });
            return rules;
        }

        var dbms = node.GetString("dbms", props);
        var context = node.GetString("context", props) ?? node.GetString("contextFilter", props);
        var labels = node.GetString("labels", props);
        var applyToRollback = node.GetBool("applyToRollback", false, props);

        var nodeProps = node.Properties;
        for (var i = 0; i < nodeProps.Count; i++)
        {
            var kvp = nodeProps[i];
            if (!ModifySqlKeys.TryGetValue(kvp.Key, out var key))
            {
                throw new ChangeLogParseException($"Unknown modifySql operation '{kvp.Key}'.", filePath, kvp.Value.LineNumber > 0 ? kvp.Value.LineNumber : null);
            }

            switch (key)
            {
                case ModifySqlKey.Skip:
                    continue;
                case ModifySqlKey.Prepend:
                    rules.Add(new ModifySqlRule
                    {
                        Mode = ModifySqlMode.Prepend,
                        Value = kvp.Value.GetString("value", props) ?? kvp.Value.AsString(props),
                        Dbms = kvp.Value.GetString("dbms", props) ?? dbms,
                        Context = kvp.Value.GetString("context", props) ?? context,
                        Labels = kvp.Value.GetString("labels", props) ?? labels,
                        ApplyToRollback = kvp.Value.GetBool("applyToRollback", applyToRollback, props)
                    });
                    break;
                case ModifySqlKey.Append:
                    rules.Add(new ModifySqlRule
                    {
                        Mode = ModifySqlMode.Append,
                        Value = kvp.Value.GetString("value", props) ?? kvp.Value.AsString(props),
                        Dbms = kvp.Value.GetString("dbms", props) ?? dbms,
                        Context = kvp.Value.GetString("context", props) ?? context,
                        Labels = kvp.Value.GetString("labels", props) ?? labels,
                        ApplyToRollback = kvp.Value.GetBool("applyToRollback", applyToRollback, props)
                    });
                    break;
                case ModifySqlKey.Replace:
                    rules.Add(new ModifySqlRule
                    {
                        Mode = ModifySqlMode.Replace,
                        Replace = kvp.Value.GetString("replace", props),
                        With = kvp.Value.GetString("with", props),
                        Dbms = kvp.Value.GetString("dbms", props) ?? dbms,
                        Context = kvp.Value.GetString("context", props) ?? context,
                        Labels = kvp.Value.GetString("labels", props) ?? labels,
                        ApplyToRollback = kvp.Value.GetBool("applyToRollback", applyToRollback, props)
                    });
                    break;
                case ModifySqlKey.RegExpReplace:
                    rules.Add(new ModifySqlRule
                    {
                        Mode = ModifySqlMode.RegExpReplace,
                        Replace = kvp.Value.GetString("replace", props),
                        With = kvp.Value.GetString("with", props),
                        Dbms = kvp.Value.GetString("dbms", props) ?? dbms,
                        Context = kvp.Value.GetString("context", props) ?? context,
                        Labels = kvp.Value.GetString("labels", props) ?? labels,
                        ApplyToRollback = kvp.Value.GetBool("applyToRollback", applyToRollback, props)
                    });
                    break;
            }
        }

        return rules;
    }

    public static ChangeBase ParseChange(string changeName, StructuredNode node, string? filePath, PropertySubstitutor? props)
    {
        if (ChangeParsers.TryGetValue(changeName, out var parser))
        {
            return parser(changeName, node, filePath, props);
        }

        throw new ChangeLogParseException($"Unknown change type '{changeName}'.", filePath, node.LineNumber > 0 ? node.LineNumber : null);
    }

    public static List<ColumnConfig> ParseColumns(StructuredNode? node, string? filePath, PropertySubstitutor? props)
    {
        if (node is null)
        {
            return [];
        }

        if (node.Kind == StructuredNodeKind.Array && node.Items is not null)
        {
            var items = node.Items;
            var list = new List<ColumnConfig>(items.Count);
            for (var i = 0; i < items.Count; i++)
            {
                var item = items[i];
                var colNode = item.GetProperty("column") ?? item;
                list.Add(ParseColumn(colNode, filePath, props));
            }

            return list;
        }

        if (node.Kind == StructuredNodeKind.Object)
        {
            var colNode = node.GetProperty("column") ?? node;
            return [ParseColumn(colNode, filePath, props)];
        }

        return [];
    }

    public static ColumnConfig ParseColumn(StructuredNode node, string? filePath, PropertySubstitutor? props)
    {
        var constraintsNode = node.GetProperty("constraints");
        return new ColumnConfig
        {
            Name = node.GetRequiredString("name", "column", filePath, props),
            Type = node.GetString("type", props),
            Value = node.GetString("value", props),
            ValueNumeric = node.GetString("valueNumeric", props),
            ValueBoolean = node.GetBool("valueBoolean", props),
            ValueDate = node.GetString("valueDate", props),
            ValueComputed = node.GetString("valueComputed", props),
            ValueSequenceNext = node.GetString("valueSequenceNext", props),
            ValueSequenceCurrent = node.GetString("valueSequenceCurrent", props),
            ValueBlobFile = node.GetString("valueBlobFile", props),
            ValueClobFile = node.GetString("valueClobFile", props),
            DefaultValue = node.GetString("defaultValue", props),
            DefaultValueNumeric = node.GetString("defaultValueNumeric", props),
            DefaultValueBoolean = node.GetBool("defaultValueBoolean", props),
            DefaultValueDate = node.GetString("defaultValueDate", props),
            DefaultValueComputed = node.GetString("defaultValueComputed", props),
            DefaultValueSequenceNext = node.GetString("defaultValueSequenceNext", props),
            DefaultValueConstraintName = node.GetString("defaultValueConstraintName", props),
            AutoIncrement = node.GetBool("autoIncrement", props),
            StartWith = node.GetInt64("startWith", props),
            IncrementBy = node.GetInt64("incrementBy", props),
            GenerationType = node.GetString("generationType", props),
            DefaultOnNull = node.GetBool("defaultOnNull", props),
            Remarks = node.GetString("remarks", props),
            Encoding = node.GetString("encoding", props),
            Computed = node.GetBool("computed", props),
            Descending = node.GetBool("descending", props),
            Constraints = constraintsNode is not null ? ParseConstraints(constraintsNode, props) : null,
            BeforeColumn = node.GetString("beforeColumn", props),
            AfterColumn = node.GetString("afterColumn", props),
            Position = node.GetInt32("position", props)
        };
    }

    public static ConstraintsConfig ParseConstraints(StructuredNode node, PropertySubstitutor? props) => new()
    {
        Nullable = node.GetBool("nullable", props),
        NotNullConstraintName = node.GetString("notNullConstraintName", props),
        PrimaryKey = node.GetBool("primaryKey", props),
        PrimaryKeyName = node.GetString("primaryKeyName", props),
        PrimaryKeyTablespace = node.GetString("primaryKeyTablespace", props),
        Unique = node.GetBool("unique", props),
        UniqueConstraintName = node.GetString("uniqueConstraintName", props),
        References = node.GetString("references", props),
        ReferencedTableCatalogName = node.GetString("referencedTableCatalogName", props),
        ReferencedTableSchemaName = node.GetString("referencedTableSchemaName", props),
        ReferencedTableName = node.GetString("referencedTableName", props),
        ReferencedColumnNames = node.GetString("referencedColumnNames", props),
        ForeignKeyName = node.GetString("foreignKeyName", props),
        DeleteCascade = node.GetBool("deleteCascade", props),
        Deferrable = node.GetBool("deferrable", props),
        InitiallyDeferred = node.GetBool("initiallyDeferred", props),
        CheckConstraint = node.GetString("checkConstraint", props),
        ValidateNullable = node.GetBool("validateNullable", props),
        ValidateUnique = node.GetBool("validateUnique", props),
        ValidatePrimaryKey = node.GetBool("validatePrimaryKey", props),
        ValidateForeignKey = node.GetBool("validateForeignKey", props)
    };

    public static List<LoadDataColumnConfig> ParseLoadDataColumns(StructuredNode? node, PropertySubstitutor? props)
    {
        if (node is null || node.Kind != StructuredNodeKind.Array || node.Items is null)
        {
            return [];
        }

        var items = node.Items;
        var list = new List<LoadDataColumnConfig>(items.Count);
        for (var i = 0; i < items.Count; i++)
        {
            var item = items[i];
            var colNode = item.GetProperty("column") ?? item;
            var typeText = colNode.GetString("type", props);
            list.Add(new LoadDataColumnConfig
            {
                Name = colNode.GetString("name", props),
                Header = colNode.GetString("header", props),
                Index = colNode.GetInt32("index", props),
                Type = string.IsNullOrWhiteSpace(typeText) ? null : ParseLoadDataColumnType(typeText),
                DefaultValue = colNode.GetString("defaultValue", props),
                DefaultValueNumeric = colNode.GetString("defaultValueNumeric", props),
                DefaultValueBoolean = colNode.GetBool("defaultValueBoolean", props),
                DefaultValueDate = colNode.GetString("defaultValueDate", props),
                DefaultValueComputed = colNode.GetString("defaultValueComputed", props),
                AllowUpdate = colNode.GetBool("allowUpdate", props),
                NullPlaceholder = colNode.GetString("nullPlaceholder", props)
            });
        }

        return list;
    }

    private static List<ColumnConfig> ParseWhereParams(StructuredNode? node, string? filePath, PropertySubstitutor? props)
    {
        if (node is null || node.Kind != StructuredNodeKind.Array || node.Items is null)
        {
            return [];
        }

        var items = node.Items;
        var list = new List<ColumnConfig>(items.Count);
        for (var i = 0; i < items.Count; i++)
        {
            var item = items[i];
            var paramNode = item.GetProperty("param") ?? item.GetProperty("column") ?? item;
            list.Add(new ColumnConfig
            {
                Name = paramNode.GetString("name", props) ?? string.Empty,
                Value = paramNode.GetString("value", props),
                ValueNumeric = paramNode.GetString("valueNumeric", props),
                ValueBoolean = paramNode.GetBool("valueBoolean", props),
                ValueDate = paramNode.GetString("valueDate", props),
                ValueComputed = paramNode.GetString("valueComputed", props),
                ValueSequenceNext = paramNode.GetString("valueSequenceNext", props),
                ValueSequenceCurrent = paramNode.GetString("valueSequenceCurrent", props)
            });
        }

        return list;
    }

    private static List<string> ParseArgs(StructuredNode? node, PropertySubstitutor? props)
    {
        if (node is null || node.Kind != StructuredNodeKind.Array || node.Items is null)
        {
            return [];
        }

        var items = node.Items;
        var args = new List<string>(items.Count);
        for (var i = 0; i < items.Count; i++)
        {
            var item = items[i];
            if (item.Kind == StructuredNodeKind.Scalar)
            {
                args.Add(item.AsString(props) ?? string.Empty);
            }
            else if (item.Kind == StructuredNodeKind.Object)
            {
                var argObj = item.GetProperty("arg") ?? item;
                var val = argObj.GetString("value", props) ?? argObj.AsString(props);
                if (val is not null)
                {
                    args.Add(val);
                }
            }
        }

        return args;
    }

    private static void AddValidCheckSums(StructuredNode node, List<string> target, PropertySubstitutor? props)
    {
        if (node.Kind == StructuredNodeKind.Scalar)
        {
            var text = node.AsString(props);
            if (!string.IsNullOrWhiteSpace(text))
            {
                target.Add(text);
            }
        }
        else if (node.Kind == StructuredNodeKind.Array && node.Items is not null)
        {
            var items = node.Items;
            for (var i = 0; i < items.Count; i++)
            {
                AddValidCheckSums(items[i], target, props);
            }
        }
    }

    public static OnValidationFail ParseOnValidationFail(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return OnValidationFail.Halt;
        }

        return OnValidationFailMap.TryGetValue(value.Trim(), out var result) ? result : OnValidationFail.Halt;
    }

    public static RunOrder ParseRunOrder(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return RunOrder.Default;
        }

        return RunOrderMap.TryGetValue(value.Trim(), out var result) ? result : RunOrder.Default;
    }

    public static ModifySqlMode ParseModifySqlMode(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return ModifySqlMode.Prepend;
        }

        return ModifySqlModeMap.TryGetValue(value.Trim(), out var result) ? result : ModifySqlMode.Prepend;
    }

    public static LoadDataColumnType ParseLoadDataColumnType(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return LoadDataColumnType.Unknown;
        }

        return LoadDataColumnTypeMap.TryGetValue(value.Trim(), out var result) ? result : LoadDataColumnType.Unknown;
    }

    // Span-based fast overloads for streaming parsers
    public static OnValidationFail ParseOnValidationFailSpan(ReadOnlySpan<char> value)
    {
        var trimmed = value.Trim();
        if (trimmed.IsEmpty)
        {
            return OnValidationFail.Halt;
        }

        return trimmed.Equals("MARK_RAN", StringComparison.OrdinalIgnoreCase) ||
               trimmed.Equals("MARKRAN", StringComparison.OrdinalIgnoreCase)
            ? OnValidationFail.MarkRan
            : OnValidationFail.Halt;
    }

    public static RunOrder ParseRunOrderSpan(ReadOnlySpan<char> value)
    {
        var trimmed = value.Trim();
        if (trimmed.IsEmpty)
        {
            return RunOrder.Default;
        }

        if (trimmed.Equals("first", StringComparison.OrdinalIgnoreCase))
        {
            return RunOrder.First;
        }

        if (trimmed.Equals("last", StringComparison.OrdinalIgnoreCase))
        {
            return RunOrder.Last;
        }

        return RunOrder.Default;
    }

    public static ModifySqlMode ParseModifySqlModeSpan(ReadOnlySpan<char> value)
    {
        var trimmed = value.Trim();
        if (trimmed.Equals("append", StringComparison.OrdinalIgnoreCase))
        {
            return ModifySqlMode.Append;
        }

        if (trimmed.Equals("replace", StringComparison.OrdinalIgnoreCase))
        {
            return ModifySqlMode.Replace;
        }

        if (trimmed.Equals("regexpreplace", StringComparison.OrdinalIgnoreCase) ||
            trimmed.Equals("regexp_replace", StringComparison.OrdinalIgnoreCase))
        {
            return ModifySqlMode.RegExpReplace;
        }

        return ModifySqlMode.Prepend;
    }
}
