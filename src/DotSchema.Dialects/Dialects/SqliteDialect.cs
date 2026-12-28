using System.Text;
using DotSchema.Core.Abstractions;
using DotSchema.Core.Changes;
using DotSchema.Core.Sql;
using DotSchema.Dialects.Sql;

namespace DotSchema.Dialects.Dialects;

public sealed class SqliteDialect : BaseSqlDialect
{
    public override string Name => "sqlite";
    public override IReadOnlyList<string> Aliases => ["sqlite3"];
    public override string DefaultSchemaName => "main";
    public override bool SupportsDdlTransactions => true;
    public override bool SupportsSchemas => false;
    public override bool SupportsSequences => false;
    public override bool SupportsSavepoints => true;
    public override int MaxBatchInsertRows => 250;
    public override bool SupportsNativeUpsert => true;

    public override string? GenerateUpsertSql(
        string qualifiedTable,
        IReadOnlyList<string> allQuotedColumns,
        IReadOnlyList<string> pkQuotedColumns,
        IReadOnlyList<string> updateQuotedColumns,
        IReadOnlyList<string> valuePlaceholders) =>
        BuildOnConflictUpsertSql(qualifiedTable, allQuotedColumns, pkQuotedColumns, updateQuotedColumns, valuePlaceholders);

    protected override bool SupportsCreateTableIfNotExists => true;
    protected override bool SupportsDropTableIfExists => false;
    protected override bool SupportsDropViewIfExists => true;
    protected override bool SupportsCreateOrReplaceView => false;
    protected override bool SupportsCommentOn => false;
    protected override bool SupportsDeferrableConstraints => true;
    protected override bool SupportsDropIndexOnTable => false;

    public override string GetCurrentTimestampExpression() => "CURRENT_TIMESTAMP";
    public override string GetCurrentUserQuery() => "SELECT 'sqlite'";

    protected override string? MapParsedDataType(string baseType, string? args, bool withTimeZone, bool isUnsigned) =>
        baseType switch
        {
            "BOOLEAN" or "BOOL" or "BIT" => "INTEGER",
            "TINYINT" or "SMALLINT" or "INT2" or "INT" or "INTEGER" or "INT4" or "MEDIUMINT" or "BIGINT" or "INT8" or "SERIAL" or "BIGSERIAL" or "SMALLSERIAL" => "INTEGER",
            "FLOAT" or "FLOAT4" or "REAL" or "DOUBLE" or "DOUBLE PRECISION" or "FLOAT8" => "REAL",
            "DECIMAL" or "NUMERIC" or "NUMBER" or "CURRENCY" or "MONEY" => args is not null ? $"NUMERIC({args})" : "NUMERIC",
            "CHAR" or "CHARACTER" or "NCHAR" => args is not null ? $"CHAR({args})" : "TEXT",
            "VARCHAR" or "CHARACTER VARYING" or "VARCHAR2" or "NVARCHAR" or "NVARCHAR2" => args is not null ? $"VARCHAR({args})" : "TEXT",
            "TEXT" or "LONGTEXT" or "MEDIUMTEXT" or "TINYTEXT" or "LONGVARCHAR" or "CLOB" or "NCLOB" or "NTEXT" => "TEXT",
            "BLOB" or "LONGBLOB" or "MEDIUMBLOB" or "TINYBLOB" or "BYTEA" or "IMAGE" or "LONGVARBINARY" or "BINARY" or "VARBINARY" => "BLOB",
            "DATE" => "TEXT",
            "TIME" => "TEXT",
            "DATETIME" or "DATETIME2" or "TIMESTAMP" or "TIMESTAMPTZ" or "TIMESTAMP_TZ" or "TIMESTAMP_NTZ" or "DATETIMEOFFSET" or "SMALLDATETIME" => "TEXT",
            "UUID" or "UNIQUEIDENTIFIER" or "GUID" => "TEXT",
            "JSON" or "JSONB" or "XML" or "XMLTYPE" => "TEXT",
            _ => base.MapParsedDataType(baseType, args, withTimeZone, isUnsigned)
        };

    public override string FormatBooleanLiteral(bool value) => value ? "1" : "0";

    public override IReadOnlyList<SqlStatement> GenerateCreateChangeLogTableSql(string tableName, string? schemaName)
    {
        var table = FormatTableName(null, null, tableName);
        var sql =
            $"CREATE TABLE {table} (" +
            $"{QuoteIdentifier("ID")} TEXT NOT NULL, " +
            $"{QuoteIdentifier("AUTHOR")} TEXT NOT NULL, " +
            $"{QuoteIdentifier("FILENAME")} TEXT NOT NULL, " +
            $"{QuoteIdentifier("DATEEXECUTED")} TEXT NOT NULL, " +
            $"{QuoteIdentifier("ORDEREXECUTED")} INTEGER NOT NULL, " +
            $"{QuoteIdentifier("EXECTYPE")} TEXT NOT NULL, " +
            $"{QuoteIdentifier("MD5SUM")} TEXT, " +
            $"{QuoteIdentifier("DESCRIPTION")} TEXT, " +
            $"{QuoteIdentifier("COMMENTS")} TEXT, " +
            $"{QuoteIdentifier("TAG")} TEXT, " +
            $"{QuoteIdentifier("LIQUIBASE")} TEXT, " +
            $"{QuoteIdentifier("CONTEXTS")} TEXT, " +
            $"{QuoteIdentifier("LABELS")} TEXT, " +
            $"{QuoteIdentifier("DEPLOYMENT_ID")} TEXT" +
            ")";
        return [new SqlStatement(sql)];
    }

    public override IReadOnlyList<SqlStatement> GenerateCreateChangeLogLockTableSql(string lockTableName, string? schemaName)
    {
        var table = FormatTableName(null, null, lockTableName);
        var sql =
            $"CREATE TABLE {table} (" +
            $"{QuoteIdentifier("ID")} INTEGER NOT NULL, " +
            $"{QuoteIdentifier("LOCKED")} INTEGER NOT NULL, " +
            $"{QuoteIdentifier("LOCKGRANTED")} TEXT, " +
            $"{QuoteIdentifier("LOCKEDBY")} TEXT, " +
            $"CONSTRAINT {QuoteIdentifier($"PK_{lockTableName}")} PRIMARY KEY ({QuoteIdentifier("ID")})" +
            ")";
        return [new SqlStatement(sql)];
    }

    protected override IReadOnlyList<SqlStatement> GenerateCreateTable(CreateTableChange change, SqlGenerationContext context)
    {
        var q = context.QuotingStrategy;
        var table = FormatQualifiedObject(change.CatalogName, change.SchemaName, change.TableName, context);
        var sb = new StringBuilder();
        sb.Append("CREATE TABLE ");
        if (change.IfNotExists == true)
        {
            sb.Append("IF NOT EXISTS ");
        }

        sb.Append(table);
        sb.Append(" (");

        var pkCount = change.Columns.Count(c => c.Constraints?.PrimaryKey == true);
        var hasSingleAutoIncPk = pkCount == 1 && change.Columns.Any(c => c.AutoIncrement == true && c.Constraints?.PrimaryKey == true);

        var definitions = new List<string>(change.Columns.Count + 2);
        var pkColumns = new List<string>();
        string? pkName = null;
        var extraConstraints = new List<string>();

        foreach (var col in change.Columns)
        {
            var isAutoIncPk = hasSingleAutoIncPk && col.AutoIncrement == true && col.Constraints?.PrimaryKey == true;
            if (isAutoIncPk)
            {
                // SQLite requires exact `INTEGER PRIMARY KEY AUTOINCREMENT`.
                var colSb = new StringBuilder();
                colSb.Append(QuoteIdentifier(col.Name, q));
                colSb.Append(" INTEGER PRIMARY KEY AUTOINCREMENT");
                if (col.Constraints?.Nullable == false)
                {
                    colSb.Append(" NOT NULL");
                }

                definitions.Add(colSb.ToString());
                continue;
            }

            if (col.Constraints?.PrimaryKey == true)
            {
                pkColumns.Add(QuoteIdentifier(col.Name, q));
                pkName ??= col.Constraints?.PrimaryKeyName;
            }

            definitions.Add(FormatColumnDefinition(col, context, inlinePrimaryKey: false, emitInlineConstraints: true, extraConstraints));
        }

        if (pkColumns.Count > 0)
        {
            definitions.Add(!string.IsNullOrWhiteSpace(pkName)
                ? $"CONSTRAINT {QuoteIdentifier(pkName, q)} PRIMARY KEY ({string.Join(", ", pkColumns)})"
                : $"PRIMARY KEY ({string.Join(", ", pkColumns)})");
        }

        definitions.AddRange(extraConstraints);
        sb.Append(string.Join(", ", definitions));
        sb.Append(')');

        return [new SqlStatement(sb.ToString())];
    }

    protected override void AppendAutoIncrementClause(StringBuilder sb, ColumnConfig col)
    {
        sb.Append(" AUTOINCREMENT");
    }

    protected override IReadOnlyList<SqlStatement> GenerateSetTableRemarks(SetTableRemarksChange change, SqlGenerationContext context) =>
        [];

    protected override IReadOnlyList<SqlStatement> GenerateSetColumnRemarks(SetColumnRemarksChange change, SqlGenerationContext context) =>
        [];

    protected override IReadOnlyList<SqlStatement> GenerateAddColumn(AddColumnChange change, SqlGenerationContext context)
    {
        var table = FormatQualifiedObject(change.CatalogName, change.SchemaName, change.TableName, context);
        var statements = new List<SqlStatement>(change.Columns.Count);
        foreach (var col in change.Columns)
        {
            // SQLite ALTER TABLE ADD COLUMN does not support separate ALTER TABLE ADD CONSTRAINT statements.
            var colDef = FormatColumnDefinition(col, context, inlinePrimaryKey: false, emitInlineConstraints: true, tableConstraints: null);
            statements.Add(new SqlStatement($"ALTER TABLE {table} ADD COLUMN {colDef}"));
        }

        return statements;
    }

    protected override IReadOnlyList<SqlStatement> GenerateCreateView(CreateViewChange change, SqlGenerationContext context)
    {
        var view = FormatQualifiedObject(change.CatalogName, change.SchemaName, change.ViewName, context);
        var query = ResolveViewQuery(change, context);
        if (change.FullDefinition == true)
        {
            return [new SqlStatement(query.Trim())];
        }

        var statements = new List<SqlStatement>(2);
        if (change.ReplaceIfExists == true)
        {
            statements.Add(new SqlStatement($"DROP VIEW IF EXISTS {view}"));
        }

        statements.Add(new SqlStatement($"CREATE VIEW {view} AS {query.Trim().TrimEnd(';')}"));
        return statements;
    }

    protected override IReadOnlyList<SqlStatement> GenerateModifyDataType(ModifyDataTypeChange change, SqlGenerationContext context) =>
        throw new NotSupportedException($"SQLite does not support ALTER TABLE MODIFY COLUMN directly ('{change.TableName}.{change.ColumnName}'). Use table recreation.");

    protected override IReadOnlyList<SqlStatement> GenerateAddPrimaryKey(AddPrimaryKeyChange change, SqlGenerationContext context) =>
        throw new NotSupportedException($"SQLite does not support ALTER TABLE ADD PRIMARY KEY directly ('{change.TableName}').");

    protected override IReadOnlyList<SqlStatement> GenerateDropPrimaryKey(DropPrimaryKeyChange change, SqlGenerationContext context) =>
        throw new NotSupportedException($"SQLite does not support ALTER TABLE DROP PRIMARY KEY directly ('{change.TableName}').");

    protected override IReadOnlyList<SqlStatement> GenerateAddForeignKeyConstraint(AddForeignKeyConstraintChange change, SqlGenerationContext context) =>
        throw new NotSupportedException($"SQLite does not support ALTER TABLE ADD FOREIGN KEY directly ('{change.BaseTableName}.{change.ConstraintName}').");

    protected override IReadOnlyList<SqlStatement> GenerateDropForeignKeyConstraint(DropForeignKeyConstraintChange change, SqlGenerationContext context) =>
        throw new NotSupportedException($"SQLite does not support ALTER TABLE DROP FOREIGN KEY directly ('{change.BaseTableName}.{change.ConstraintName}').");

    protected override IReadOnlyList<SqlStatement> GenerateAddUniqueConstraint(AddUniqueConstraintChange change, SqlGenerationContext context)
    {
        var q = context.QuotingStrategy;
        var table = FormatQualifiedObject(change.CatalogName, change.SchemaName, change.TableName, context);
        var rawName = !string.IsNullOrWhiteSpace(change.ConstraintName) &&
                      !change.ConstraintName.StartsWith("sqlite_", StringComparison.OrdinalIgnoreCase)
            ? change.ConstraintName
            : $"UQ_{change.TableName}_{change.ColumnNames.Replace(',', '_').Replace(" ", "", StringComparison.Ordinal)}";
        var idxName = QuoteIdentifier(rawName, q);
        var cols = string.Join(", ", SqlDialectHelpers.SplitColumnList(change.ColumnNames).Select(c => QuoteIdentifier(c, q)));
        return [new SqlStatement($"CREATE UNIQUE INDEX {idxName} ON {table}({cols})")];
    }

    protected override IReadOnlyList<SqlStatement> GenerateDropUniqueConstraint(DropUniqueConstraintChange change, SqlGenerationContext context)
    {
        var q = context.QuotingStrategy;
        return [new SqlStatement($"DROP INDEX IF EXISTS {QuoteIdentifier(change.ConstraintName, q)}")];
    }

    protected override IReadOnlyList<SqlStatement> GenerateDropCheckConstraint(DropCheckConstraintChange change, SqlGenerationContext context) =>
        throw new NotSupportedException($"SQLite does not support ALTER TABLE DROP CONSTRAINT directly ('{change.TableName}.{change.ConstraintName}').");

    protected override IReadOnlyList<SqlStatement> GenerateAddCheckConstraint(AddCheckConstraintChange change, SqlGenerationContext context) =>
        throw new NotSupportedException($"SQLite does not support ALTER TABLE ADD CHECK CONSTRAINT directly ('{change.TableName}.{change.ConstraintName}').");

    protected override IReadOnlyList<SqlStatement> GenerateAddDefaultValue(AddDefaultValueChange change, SqlGenerationContext context) =>
        throw new NotSupportedException($"SQLite does not support ALTER TABLE ALTER COLUMN SET DEFAULT directly ('{change.TableName}.{change.ColumnName}').");

    protected override IReadOnlyList<SqlStatement> GenerateDropDefaultValue(DropDefaultValueChange change, SqlGenerationContext context) =>
        throw new NotSupportedException($"SQLite does not support ALTER TABLE ALTER COLUMN DROP DEFAULT directly ('{change.TableName}.{change.ColumnName}').");

    protected override IReadOnlyList<SqlStatement> GenerateAddNotNullConstraint(AddNotNullConstraintChange change, SqlGenerationContext context) =>
        throw new NotSupportedException($"SQLite does not support ALTER TABLE ALTER COLUMN SET NOT NULL directly ('{change.TableName}.{change.ColumnName}').");

    protected override IReadOnlyList<SqlStatement> GenerateDropNotNullConstraint(DropNotNullConstraintChange change, SqlGenerationContext context) =>
        throw new NotSupportedException($"SQLite does not support ALTER TABLE ALTER COLUMN DROP NOT NULL directly ('{change.TableName}.{change.ColumnName}').");

    protected override IReadOnlyList<SqlStatement> GenerateAddAutoIncrement(AddAutoIncrementChange change, SqlGenerationContext context) =>
        throw new NotSupportedException($"SQLite does not support ALTER TABLE ADD AUTOINCREMENT directly ('{change.TableName}.{change.ColumnName}').");

    protected override IReadOnlyList<SqlStatement> GenerateDropTable(DropTableChange change, SqlGenerationContext context)
    {
        var table = FormatQualifiedObject(change.CatalogName, change.SchemaName, change.TableName, context);
        return [new SqlStatement($"DROP TABLE {table}")];
    }
}
