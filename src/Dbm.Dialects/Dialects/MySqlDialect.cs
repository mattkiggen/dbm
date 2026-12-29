using System.Text;
using Dbm.Core.Abstractions;
using Dbm.Core.Changes;
using Dbm.Core.Model;
using Dbm.Core.Sql;
using Dbm.Dialects.Sql;

namespace Dbm.Dialects.Dialects;

public class MySqlDialect : BaseSqlDialect
{
    public override string Name => "mysql";
    public override IReadOnlyList<string> Aliases => ["mysql8"];
    public override string DefaultSchemaName => string.Empty;
    public override bool SupportsDdlTransactions => false;
    public override bool SupportsSchemas => true;
    public override bool SupportsSequences => false;
    public override bool SupportsSavepoints => true;
    public override int MaxBatchInsertRows => 250;
    public override bool SupportsNativeUpsert => true;

    public override string? GenerateUpsertSql(
        string qualifiedTable,
        IReadOnlyList<string> allQuotedColumns,
        IReadOnlyList<string> pkQuotedColumns,
        IReadOnlyList<string> updateQuotedColumns,
        IReadOnlyList<string> valuePlaceholders)
    {
        var sb = new StringBuilder(128 + qualifiedTable.Length);
        sb.Append(updateQuotedColumns.Count == 0 ? "INSERT IGNORE INTO " : "INSERT INTO ");
        sb.Append(qualifiedTable);
        sb.Append(" (");
        AppendJoined(sb, allQuotedColumns);
        sb.Append(") VALUES (");
        AppendJoined(sb, valuePlaceholders);
        sb.Append(')');

        if (updateQuotedColumns.Count > 0)
        {
            sb.Append(" ON DUPLICATE KEY UPDATE ");
            for (var i = 0; i < updateQuotedColumns.Count; i++)
            {
                if (i > 0)
                {
                    sb.Append(", ");
                }

                var col = updateQuotedColumns[i];
                sb.Append(col);
                sb.Append(" = VALUES(");
                sb.Append(col);
                sb.Append(')');
            }
        }

        return sb.ToString();
    }

    protected override string IdentifierQuoteStart => "`";
    protected override string IdentifierQuoteEnd => "`";
    protected override string IdentifierQuoteEscape => "``";

    protected override bool SupportsCreateTableIfNotExists => true;
    protected override bool SupportsDropTableIfExists => false;
    protected override bool SupportsDropViewIfExists => true;
    protected override bool SupportsCreateOrReplaceView => true;
    protected override bool SupportsCommentOn => false;
    protected override bool SupportsDeferrableConstraints => false;
    protected override bool SupportsDropIndexOnTable => true;

    public override string GetCurrentTimestampExpression() => "NOW()";
    public override string GetCurrentUserQuery() => "SELECT CURRENT_USER()";

    public override string? GenerateSetDefaultSchemaSql(string schemaName) =>
        string.IsNullOrWhiteSpace(schemaName) ? null : $"USE {QuoteIdentifier(schemaName)}";

    protected override string? MapParsedDataType(string baseType, string? args, bool withTimeZone, bool isUnsigned)
    {
        var unsigned = isUnsigned ? " UNSIGNED" : string.Empty;
        return baseType switch
        {
            "BOOLEAN" or "BOOL" or "BIT" => "TINYINT(1)",
            "TINYINT" => "TINYINT" + unsigned,
            "SMALLINT" or "INT2" or "SMALLSERIAL" => "SMALLINT" + unsigned,
            "MEDIUMINT" => "MEDIUMINT" + unsigned,
            "INT" or "INTEGER" or "INT4" or "SERIAL" => "INT" + unsigned,
            "BIGINT" or "INT8" or "BIGSERIAL" => "BIGINT" + unsigned,
            "FLOAT" or "FLOAT4" or "REAL" => args is not null ? $"FLOAT({args})" : "FLOAT",
            "DOUBLE" or "DOUBLE PRECISION" or "FLOAT8" => args is not null ? $"DOUBLE({args})" : "DOUBLE",
            "DECIMAL" or "NUMERIC" or "NUMBER" => args is not null ? $"DECIMAL({args})" : "DECIMAL",
            "CURRENCY" or "MONEY" => "DECIMAL(19, 4)",
            "CHAR" or "CHARACTER" or "NCHAR" => args is not null ? $"CHAR({args})" : "CHAR(1)",
            "VARCHAR" or "CHARACTER VARYING" or "VARCHAR2" or "NVARCHAR" or "NVARCHAR2" => args is not null ? $"VARCHAR({args})" : "VARCHAR(255)",
            "TEXT" => "TEXT",
            "TINYTEXT" => "TINYTEXT",
            "MEDIUMTEXT" => "MEDIUMTEXT",
            "LONGTEXT" or "LONGVARCHAR" or "CLOB" or "NCLOB" or "NTEXT" => "LONGTEXT",
            "BLOB" or "LONGBLOB" or "BYTEA" or "IMAGE" or "LONGVARBINARY" => "LONGBLOB",
            "TINYBLOB" => "TINYBLOB",
            "MEDIUMBLOB" => "MEDIUMBLOB",
            "BINARY" => args is not null ? $"BINARY({args})" : "BINARY",
            "VARBINARY" => args is not null ? $"VARBINARY({args})" : "VARBINARY(255)",
            "DATE" => "DATE",
            "TIME" => args is not null ? $"TIME({args})" : "TIME",
            "DATETIME" or "DATETIME2" or "TIMESTAMP" or "TIMESTAMPTZ" or "TIMESTAMP_TZ" or "TIMESTAMP_NTZ" or "DATETIMEOFFSET" or "SMALLDATETIME" =>
                args is not null ? $"DATETIME({args})" : "DATETIME",
            "UUID" or "UNIQUEIDENTIFIER" or "GUID" => "CHAR(36)",
            "JSON" or "JSONB" => "JSON",
            "XML" or "XMLTYPE" => "LONGTEXT",
            _ => base.MapParsedDataType(baseType, args, withTimeZone, isUnsigned)
        };
    }

    public override string FormatBooleanLiteral(bool value) => value ? "1" : "0";

    protected override void AppendAutoIncrementClause(StringBuilder sb, ColumnConfig col)
    {
        sb.Append(" AUTO_INCREMENT");
    }

    protected override string FormatTableTablespace(string tablespace, ObjectQuotingStrategy strategy) =>
        $" TABLESPACE {QuoteIdentifier(tablespace, strategy)}";

    protected override string FormatColumnDefinition(
        ColumnConfig col,
        SqlGenerationContext context,
        bool inlinePrimaryKey,
        bool emitInlineConstraints,
        List<string>? tableConstraints)
    {
        var def = base.FormatColumnDefinition(col, context, inlinePrimaryKey, emitInlineConstraints, tableConstraints);
        if (!string.IsNullOrEmpty(col.Remarks))
        {
            def += $" COMMENT {SqlDialectHelpers.QuoteStringLiteral(col.Remarks)}";
        }

        return def;
    }

    protected override IReadOnlyList<SqlStatement> GenerateCreateTable(CreateTableChange change, SqlGenerationContext context)
    {
        var statements = base.GenerateCreateTable(change, context).ToList();
        if (statements.Count > 0 && !string.IsNullOrEmpty(change.Remarks))
        {
            statements[0] = statements[0] with
            {
                Sql = $"{statements[0].Sql} COMMENT={SqlDialectHelpers.QuoteStringLiteral(change.Remarks)}"
            };
        }

        return statements;
    }

    protected override IReadOnlyList<SqlStatement> GenerateRenameTable(RenameTableChange change, SqlGenerationContext context)
    {
        var oldTable = FormatQualifiedObject(change.CatalogName, change.SchemaName, change.OldTableName, context);
        var newTable = FormatQualifiedObject(change.CatalogName, change.SchemaName, change.NewTableName, context);
        return [new SqlStatement($"RENAME TABLE {oldTable} TO {newTable}")];
    }

    protected override IReadOnlyList<SqlStatement> GenerateSetTableRemarks(SetTableRemarksChange change, SqlGenerationContext context)
    {
        var table = FormatQualifiedObject(change.CatalogName, change.SchemaName, change.TableName, context);
        return [new SqlStatement($"ALTER TABLE {table} COMMENT = {SqlDialectHelpers.QuoteStringLiteral(change.Remarks ?? string.Empty)}")];
    }

    protected override IReadOnlyList<SqlStatement> GenerateSetColumnRemarks(SetColumnRemarksChange change, SqlGenerationContext context)
    {
        var q = context.QuotingStrategy;
        var table = FormatQualifiedObject(change.CatalogName, change.SchemaName, change.TableName, context);
        var col = QuoteIdentifier(change.ColumnName, q);
        var dataType = MapDataType(change.ColumnDataType ?? "VARCHAR(255)");
        return [new SqlStatement($"ALTER TABLE {table} MODIFY COLUMN {col} {dataType} COMMENT {SqlDialectHelpers.QuoteStringLiteral(change.Remarks ?? string.Empty)}")];
    }

    protected override IReadOnlyList<SqlStatement> GenerateRenameColumn(RenameColumnChange change, SqlGenerationContext context)
    {
        var q = context.QuotingStrategy;
        var table = FormatQualifiedObject(change.CatalogName, change.SchemaName, change.TableName, context);
        var oldCol = QuoteIdentifier(change.OldColumnName, q);
        var newCol = QuoteIdentifier(change.NewColumnName, q);
        if (!string.IsNullOrWhiteSpace(change.ColumnDataType))
        {
            var dt = MapDataType(change.ColumnDataType);
            var comment = !string.IsNullOrEmpty(change.Remarks) ? $" COMMENT {SqlDialectHelpers.QuoteStringLiteral(change.Remarks)}" : string.Empty;
            return [new SqlStatement($"ALTER TABLE {table} CHANGE COLUMN {oldCol} {newCol} {dt}{comment}")];
        }

        return [new SqlStatement($"ALTER TABLE {table} RENAME COLUMN {oldCol} TO {newCol}")];
    }

    protected override IReadOnlyList<SqlStatement> GenerateModifyDataType(ModifyDataTypeChange change, SqlGenerationContext context)
    {
        var q = context.QuotingStrategy;
        var table = FormatQualifiedObject(change.CatalogName, change.SchemaName, change.TableName, context);
        return [new SqlStatement($"ALTER TABLE {table} MODIFY COLUMN {QuoteIdentifier(change.ColumnName, q)} {MapDataType(change.NewDataType)}")];
    }

    protected override IReadOnlyList<SqlStatement> GenerateAddAutoIncrement(AddAutoIncrementChange change, SqlGenerationContext context)
    {
        var q = context.QuotingStrategy;
        var table = FormatQualifiedObject(change.CatalogName, change.SchemaName, change.TableName, context);
        var dt = MapDataType(change.ColumnDataType ?? "INT");
        var statements = new List<SqlStatement>
        {
            new($"ALTER TABLE {table} MODIFY COLUMN {QuoteIdentifier(change.ColumnName, q)} {dt} NOT NULL AUTO_INCREMENT")
        };

        if (change.StartWith.HasValue)
        {
            statements.Add(new SqlStatement($"ALTER TABLE {table} AUTO_INCREMENT = {change.StartWith.Value}"));
        }

        return statements;
    }

    protected override IReadOnlyList<SqlStatement> GenerateAddNotNullConstraint(AddNotNullConstraintChange change, SqlGenerationContext context)
    {
        var q = context.QuotingStrategy;
        var table = FormatQualifiedObject(change.CatalogName, change.SchemaName, change.TableName, context);
        var col = QuoteIdentifier(change.ColumnName, q);
        var statements = new List<SqlStatement>(2);

        if (change.DefaultNullValue is not null)
        {
            var val = SqlDialectHelpers.IsNullOrFunctionToken(change.DefaultNullValue)
                ? change.DefaultNullValue
                : FormatTypedLiteral(change.DefaultNullValue, change.ColumnDataType);
            statements.Add(new SqlStatement($"UPDATE {table} SET {col} = {val} WHERE {col} IS NULL"));
        }

        var dt = MapDataType(change.ColumnDataType ?? "VARCHAR(255)");
        statements.Add(new SqlStatement($"ALTER TABLE {table} MODIFY COLUMN {col} {dt} NOT NULL"));
        return statements;
    }

    protected override IReadOnlyList<SqlStatement> GenerateDropNotNullConstraint(DropNotNullConstraintChange change, SqlGenerationContext context)
    {
        var q = context.QuotingStrategy;
        var table = FormatQualifiedObject(change.CatalogName, change.SchemaName, change.TableName, context);
        var dt = MapDataType(change.ColumnDataType ?? "VARCHAR(255)");
        return [new SqlStatement($"ALTER TABLE {table} MODIFY COLUMN {QuoteIdentifier(change.ColumnName, q)} {dt} NULL")];
    }

    protected override IReadOnlyList<SqlStatement> GenerateDropPrimaryKey(DropPrimaryKeyChange change, SqlGenerationContext context)
    {
        var table = FormatQualifiedObject(change.CatalogName, change.SchemaName, change.TableName, context);
        return [new SqlStatement($"ALTER TABLE {table} DROP PRIMARY KEY")];
    }

    protected override IReadOnlyList<SqlStatement> GenerateDropForeignKeyConstraint(DropForeignKeyConstraintChange change, SqlGenerationContext context)
    {
        var q = context.QuotingStrategy;
        var table = FormatQualifiedObject(change.BaseTableCatalogName, change.BaseTableSchemaName, change.BaseTableName, context);
        return [new SqlStatement($"ALTER TABLE {table} DROP FOREIGN KEY {QuoteIdentifier(change.ConstraintName, q)}")];
    }

    protected override IReadOnlyList<SqlStatement> GenerateDropUniqueConstraint(DropUniqueConstraintChange change, SqlGenerationContext context)
    {
        var q = context.QuotingStrategy;
        var table = FormatQualifiedObject(change.CatalogName, change.SchemaName, change.TableName, context);
        return [new SqlStatement($"ALTER TABLE {table} DROP INDEX {QuoteIdentifier(change.ConstraintName, q)}")];
    }

    protected override IReadOnlyList<SqlStatement> GenerateDropCheckConstraint(DropCheckConstraintChange change, SqlGenerationContext context)
    {
        var q = context.QuotingStrategy;
        var table = FormatQualifiedObject(change.CatalogName, change.SchemaName, change.TableName, context);
        return [new SqlStatement($"ALTER TABLE {table} DROP CHECK {QuoteIdentifier(change.ConstraintName, q)}")];
    }

    protected override IReadOnlyList<SqlStatement> GenerateRenameView(RenameViewChange change, SqlGenerationContext context)
    {
        var oldView = FormatQualifiedObject(change.CatalogName, change.SchemaName, change.OldViewName, context);
        var newView = FormatQualifiedObject(change.CatalogName, change.SchemaName, change.NewViewName, context);
        return [new SqlStatement($"RENAME TABLE {oldView} TO {newView}")];
    }

    protected override string FormatConcatExpression(string col1, string joinString, string col2) =>
        $"CONCAT({col1}, {SqlDialectHelpers.QuoteStringLiteral(joinString)}, {col2})";

    protected override string FormatUpsertStatement(
        string table,
        string columnList,
        string valueList,
        IReadOnlyList<(string Name, string Quoted, string ValueSql, bool IsPk, bool AllowUpdate)> pkCols,
        IReadOnlyList<(string Name, string Quoted, string ValueSql, bool IsPk, bool AllowUpdate)> updateCols)
    {
        if (updateCols.Count == 0)
        {
            return $"INSERT IGNORE INTO {table} ({columnList}) VALUES ({valueList})";
        }

        var setClause = string.Join(", ", updateCols.Select(c => $"{c.Quoted} = {c.ValueSql}"));
        return $"INSERT INTO {table} ({columnList}) VALUES ({valueList}) ON DUPLICATE KEY UPDATE {setClause}";
    }

    protected override IReadOnlyList<SqlStatement> GenerateDropIndex(DropIndexChange change, SqlGenerationContext context)
    {
        var q = context.QuotingStrategy;
        var table = !string.IsNullOrWhiteSpace(change.TableName)
            ? FormatQualifiedObject(change.CatalogName, change.SchemaName, change.TableName, context)
            : throw new NotSupportedException($"MySQL DROP INDEX '{change.IndexName}' requires tableName.");
        return [new SqlStatement($"DROP INDEX {QuoteIdentifier(change.IndexName, q)} ON {table}")];
    }
}

public sealed class MariaDbDialect : MySqlDialect
{
    public override string Name => "mariadb";
    public override IReadOnlyList<string> Aliases => ["maria"];
    public override bool SupportsSequences => true;
    protected override bool SupportsSequenceDataType => false;

    public override string FormatSequenceNextValue(string sequenceName, SqlGenerationContext? context = null)
    {
        var q = context?.QuotingStrategy ?? ObjectQuotingStrategy.Legacy;
        return $"NEXT VALUE FOR {QuoteQualifiedSequence(sequenceName, q)}";
    }

    public override string FormatSequenceCurrentValue(string sequenceName, SqlGenerationContext? context = null)
    {
        var q = context?.QuotingStrategy ?? ObjectQuotingStrategy.Legacy;
        return $"PREVIOUS VALUE FOR {QuoteQualifiedSequence(sequenceName, q)}";
    }
}
