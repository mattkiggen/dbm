using System.Text;
using DotSchema.Core.Abstractions;
using DotSchema.Core.Changes;
using DotSchema.Core.Model;
using DotSchema.Core.Sql;
using DotSchema.Dialects.Sql;

namespace DotSchema.Dialects.Dialects;

public class MsSqlDialect : BaseSqlDialect
{
    public override string Name => "mssql";
    public override IReadOnlyList<string> Aliases => ["sqlserver", "sql_server", "tsql"];
    public override string DefaultSchemaName => "dbo";
    public override bool SupportsDdlTransactions => true;
    public override bool SupportsSchemas => true;
    public override bool SupportsSequences => true;
    public override bool SupportsSavepoints => true;
    public override int MaxBatchInsertRows => 250;

    public override string GenerateSavepointSql(string savepointName) => $"SAVE TRANSACTION {savepointName}";
    public override string GenerateReleaseSavepointSql(string savepointName) => string.Empty;
    public override string GenerateRollbackToSavepointSql(string savepointName) => $"ROLLBACK TRANSACTION {savepointName}";

    protected override string IdentifierQuoteStart => "[";
    protected override string IdentifierQuoteEnd => "]";
    protected override string IdentifierQuoteEscape => "]]";

    protected override bool SupportsCreateTableIfNotExists => false;
    protected override bool SupportsDropTableIfExists => false;
    protected override bool SupportsDropViewIfExists => true;
    protected override bool SupportsCreateOrReplaceView => false;
    protected override bool SupportsCommentOn => false;
    protected override bool SupportsDeferrableConstraints => false;
    protected override bool SupportsDropIndexOnTable => true;

    public override string GetCurrentTimestampExpression() => "GETDATE()";
    public override string GetCurrentUserQuery() => "SELECT SUSER_SNAME()";

    protected override string? MapParsedDataType(string baseType, string? args, bool withTimeZone, bool isUnsigned) =>
        baseType switch
        {
            "BOOLEAN" or "BOOL" or "BIT" => "BIT",
            "TINYINT" => "TINYINT",
            "SMALLINT" or "INT2" or "SMALLSERIAL" => "SMALLINT",
            "INT" or "INTEGER" or "INT4" or "MEDIUMINT" or "SERIAL" => "INT",
            "BIGINT" or "INT8" or "BIGSERIAL" => "BIGINT",
            "FLOAT" or "FLOAT4" or "REAL" => "REAL",
            "DOUBLE" or "DOUBLE PRECISION" or "FLOAT8" => "FLOAT",
            "DECIMAL" or "NUMERIC" or "NUMBER" => args is not null ? $"DECIMAL({args})" : "DECIMAL(18, 0)",
            "CURRENCY" or "MONEY" => "MONEY",
            "CHAR" or "CHARACTER" => args is not null ? $"CHAR({args})" : "CHAR(1)",
            "NCHAR" => args is not null ? $"NCHAR({args})" : "NCHAR(1)",
            "VARCHAR" or "CHARACTER VARYING" or "VARCHAR2" => args is not null ? $"VARCHAR({args})" : "VARCHAR(255)",
            "NVARCHAR" or "NVARCHAR2" => args is not null ? $"NVARCHAR({args})" : "NVARCHAR(255)",
            "TEXT" or "LONGTEXT" or "MEDIUMTEXT" or "TINYTEXT" or "LONGVARCHAR" or "CLOB" => "NVARCHAR(MAX)",
            "NCLOB" or "NTEXT" => "NVARCHAR(MAX)",
            "BLOB" or "LONGBLOB" or "MEDIUMBLOB" or "TINYBLOB" or "BYTEA" or "IMAGE" or "LONGVARBINARY" => "VARBINARY(MAX)",
            "BINARY" => args is not null ? $"BINARY({args})" : "BINARY",
            "VARBINARY" => args is not null ? $"VARBINARY({args})" : "VARBINARY(255)",
            "DATE" => "DATE",
            "TIME" => args is not null ? $"TIME({args})" : "TIME",
            "DATETIME" or "DATETIME2" or "TIMESTAMP" or "TIMESTAMP_NTZ" or "SMALLDATETIME" =>
                withTimeZone ? FormatTimestampWithTimeZone(args) : FormatTimestamp(args),
            "TIMESTAMPTZ" or "TIMESTAMP_TZ" or "DATETIMEOFFSET" => FormatTimestampWithTimeZone(args),
            "UUID" or "UNIQUEIDENTIFIER" or "GUID" => "UNIQUEIDENTIFIER",
            "JSON" or "JSONB" => "NVARCHAR(MAX)",
            "XML" or "XMLTYPE" => "XML",
            _ => base.MapParsedDataType(baseType, args, withTimeZone, isUnsigned)
        };

    protected override string FormatTimestamp(string? args) =>
        args is not null ? $"DATETIME2({args})" : "DATETIME2";

    protected override string FormatTimestampWithTimeZone(string? args) =>
        args is not null ? $"DATETIMEOFFSET({args})" : "DATETIMEOFFSET";

    public override string FormatBooleanLiteral(bool value) => value ? "1" : "0";
    public override string FormatBlobLiteral(byte[] bytes) => $"0x{SqlDialectHelpers.ToHexString(bytes)}";

    protected override void AppendAutoIncrementClause(StringBuilder sb, ColumnConfig col)
    {
        var start = col.StartWith ?? 1;
        var inc = col.IncrementBy ?? 1;
        sb.Append($" IDENTITY({start}, {inc})");
    }

    protected override string FormatTableTablespace(string tablespace, ObjectQuotingStrategy strategy) =>
        $" ON {QuoteIdentifier(tablespace, strategy)}";

    protected override string FormatIndexTablespace(string tablespace, ObjectQuotingStrategy strategy) =>
        $" ON {QuoteIdentifier(tablespace, strategy)}";

    protected override IReadOnlyList<SqlStatement> GenerateCreateTable(CreateTableChange change, SqlGenerationContext context)
    {
        var statements = base.GenerateCreateTable(change, context).ToList();
        if (change.IfNotExists == true && statements.Count > 0)
        {
            var table = FormatQualifiedObject(change.CatalogName, change.SchemaName, change.TableName, context);
            statements[0] = statements[0] with
            {
                Sql = $"IF OBJECT_ID(N'{SqlDialectHelpers.EscapeStringLiteral(table)}', N'U') IS NULL {statements[0].Sql}"
            };
        }

        return statements;
    }

    protected override IReadOnlyList<SqlStatement> GenerateAddColumn(AddColumnChange change, SqlGenerationContext context)
    {
        var table = FormatQualifiedObject(change.CatalogName, change.SchemaName, change.TableName, context);
        var statements = new List<SqlStatement>();

        foreach (var col in change.Columns)
        {
            var tableConstraints = new List<string>();
            var colDef = FormatColumnDefinition(col, context, inlinePrimaryKey: false, emitInlineConstraints: true, tableConstraints);
            statements.Add(new SqlStatement($"ALTER TABLE {table} ADD {colDef}"));

            foreach (var constraint in tableConstraints)
            {
                statements.Add(new SqlStatement($"ALTER TABLE {table} ADD {constraint}"));
            }
        }

        return statements;
    }

    protected override IReadOnlyList<SqlStatement> GenerateRenameTable(RenameTableChange change, SqlGenerationContext context)
    {
        var oldTable = FormatQualifiedObject(change.CatalogName, change.SchemaName, change.OldTableName, context);
        return [new SqlStatement($"EXEC sp_rename '{SqlDialectHelpers.EscapeStringLiteral(oldTable)}', '{SqlDialectHelpers.EscapeStringLiteral(change.NewTableName)}'")];
    }

    protected override IReadOnlyList<SqlStatement> GenerateRenameColumn(RenameColumnChange change, SqlGenerationContext context)
    {
        var table = FormatQualifiedObject(change.CatalogName, change.SchemaName, change.TableName, context);
        var target = $"{table}.{change.OldColumnName}";
        return [new SqlStatement($"EXEC sp_rename '{SqlDialectHelpers.EscapeStringLiteral(target)}', '{SqlDialectHelpers.EscapeStringLiteral(change.NewColumnName)}', 'COLUMN'")];
    }

    protected override IReadOnlyList<SqlStatement> GenerateModifyDataType(ModifyDataTypeChange change, SqlGenerationContext context)
    {
        var q = context.QuotingStrategy;
        var table = FormatQualifiedObject(change.CatalogName, change.SchemaName, change.TableName, context);
        return [new SqlStatement($"ALTER TABLE {table} ALTER COLUMN {QuoteIdentifier(change.ColumnName, q)} {MapDataType(change.NewDataType)}")];
    }

    protected override IReadOnlyList<SqlStatement> GenerateAddDefaultValue(AddDefaultValueChange change, SqlGenerationContext context)
    {
        var q = context.QuotingStrategy;
        var table = FormatQualifiedObject(change.CatalogName, change.SchemaName, change.TableName, context);
        var expr = FormatDefaultValue(
            change.DefaultValue,
            change.DefaultValueNumeric,
            change.DefaultValueBoolean,
            change.DefaultValueDate,
            change.DefaultValueComputed,
            change.DefaultValueSequenceNext,
            context);
        var constraintName = !string.IsNullOrWhiteSpace(change.DefaultValueConstraintName)
            ? change.DefaultValueConstraintName
            : $"DF_{change.TableName}_{change.ColumnName}";
        return [new SqlStatement($"ALTER TABLE {table} ADD CONSTRAINT {QuoteIdentifier(constraintName, q)} DEFAULT {expr} FOR {QuoteIdentifier(change.ColumnName, q)}")];
    }

    protected override IReadOnlyList<SqlStatement> GenerateDropDefaultValue(DropDefaultValueChange change, SqlGenerationContext context)
    {
        var q = context.QuotingStrategy;
        var table = FormatQualifiedObject(change.CatalogName, change.SchemaName, change.TableName, context);
        var schema = string.IsNullOrWhiteSpace(change.SchemaName) ? DefaultSchemaName : change.SchemaName;
        var sql =
            $"DECLARE @df_{change.ColumnName} nvarchar(256); " +
            $"SELECT @df_{change.ColumnName} = dc.name FROM sys.default_constraints dc " +
            $"INNER JOIN sys.columns c ON dc.parent_object_id = c.object_id AND dc.parent_column_id = c.column_id " +
            $"WHERE dc.parent_object_id = OBJECT_ID(N'{SqlDialectHelpers.EscapeStringLiteral($"{schema}.{change.TableName}")}') " +
            $"AND c.name = N'{SqlDialectHelpers.EscapeStringLiteral(change.ColumnName)}'; " +
            $"IF @df_{change.ColumnName} IS NOT NULL EXEC(N'ALTER TABLE {SqlDialectHelpers.EscapeStringLiteral(table)} DROP CONSTRAINT ' + QUOTENAME(@df_{change.ColumnName}))";
        return [new SqlStatement(sql)];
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

        var dt = MapDataType(change.ColumnDataType ?? "NVARCHAR(255)");
        statements.Add(new SqlStatement($"ALTER TABLE {table} ALTER COLUMN {col} {dt} NOT NULL"));
        return statements;
    }

    protected override IReadOnlyList<SqlStatement> GenerateDropNotNullConstraint(DropNotNullConstraintChange change, SqlGenerationContext context)
    {
        var q = context.QuotingStrategy;
        var table = FormatQualifiedObject(change.CatalogName, change.SchemaName, change.TableName, context);
        var dt = MapDataType(change.ColumnDataType ?? "NVARCHAR(255)");
        return [new SqlStatement($"ALTER TABLE {table} ALTER COLUMN {QuoteIdentifier(change.ColumnName, q)} {dt} NULL")];
    }

    protected override IReadOnlyList<SqlStatement> GenerateSetTableRemarks(SetTableRemarksChange change, SqlGenerationContext context)
    {
        var schema = string.IsNullOrWhiteSpace(change.SchemaName) ? (context.DefaultSchemaName ?? DefaultSchemaName) : change.SchemaName;
        var remarks = SqlDialectHelpers.EscapeStringLiteral(change.Remarks ?? string.Empty);
        return [new SqlStatement(
            $"EXEC sys.sp_addextendedproperty @name=N'MS_Description', @value=N'{remarks}', " +
            $"@level0type=N'SCHEMA', @level0name=N'{SqlDialectHelpers.EscapeStringLiteral(schema)}', " +
            $"@level1type=N'TABLE', @level1name=N'{SqlDialectHelpers.EscapeStringLiteral(change.TableName)}'")];
    }

    protected override IReadOnlyList<SqlStatement> GenerateSetColumnRemarks(SetColumnRemarksChange change, SqlGenerationContext context)
    {
        var schema = string.IsNullOrWhiteSpace(change.SchemaName) ? (context.DefaultSchemaName ?? DefaultSchemaName) : change.SchemaName;
        var remarks = SqlDialectHelpers.EscapeStringLiteral(change.Remarks ?? string.Empty);
        return [new SqlStatement(
            $"EXEC sys.sp_addextendedproperty @name=N'MS_Description', @value=N'{remarks}', " +
            $"@level0type=N'SCHEMA', @level0name=N'{SqlDialectHelpers.EscapeStringLiteral(schema)}', " +
            $"@level1type=N'TABLE', @level1name=N'{SqlDialectHelpers.EscapeStringLiteral(change.TableName)}', " +
            $"@level2type=N'COLUMN', @level2name=N'{SqlDialectHelpers.EscapeStringLiteral(change.ColumnName)}'")];
    }

    protected override IReadOnlyList<SqlStatement> GenerateCreateView(CreateViewChange change, SqlGenerationContext context)
    {
        var view = FormatQualifiedObject(change.CatalogName, change.SchemaName, change.ViewName, context);
        var query = ResolveViewQuery(change, context);
        if (change.FullDefinition == true)
        {
            return [new SqlStatement(query.Trim())];
        }

        var kw = change.ReplaceIfExists == true ? "CREATE OR ALTER VIEW" : "CREATE VIEW";
        return [new SqlStatement($"{kw} {view} AS {query.Trim().TrimEnd(';')}")];
    }

    protected override IReadOnlyList<SqlStatement> GenerateRenameView(RenameViewChange change, SqlGenerationContext context)
    {
        var oldView = FormatQualifiedObject(change.CatalogName, change.SchemaName, change.OldViewName, context);
        return [new SqlStatement($"EXEC sp_rename '{SqlDialectHelpers.EscapeStringLiteral(oldView)}', '{SqlDialectHelpers.EscapeStringLiteral(change.NewViewName)}'")];
    }

    protected override IReadOnlyList<SqlStatement> GenerateRenameSequence(RenameSequenceChange change, SqlGenerationContext context)
    {
        var oldSeq = FormatQualifiedObject(change.CatalogName, change.SchemaName, change.OldSequenceName, context);
        return [new SqlStatement($"EXEC sp_rename '{SqlDialectHelpers.EscapeStringLiteral(oldSeq)}', '{SqlDialectHelpers.EscapeStringLiteral(change.NewSequenceName)}'")];
    }

    protected override string FormatConcatExpression(string col1, string joinString, string col2) =>
        $"{col1} + {SqlDialectHelpers.QuoteStringLiteral(joinString)} + {col2}";

    protected override string FormatUpsertStatement(
        string table,
        string columnList,
        string valueList,
        IReadOnlyList<(string Name, string Quoted, string ValueSql, bool IsPk, bool AllowUpdate)> pkCols,
        IReadOnlyList<(string Name, string Quoted, string ValueSql, bool IsPk, bool AllowUpdate)> updateCols)
    {
        var match = string.Join(" AND ", pkCols.Select(c => $"t.{c.Quoted} = {c.ValueSql}"));
        if (updateCols.Count == 0)
        {
            return $"MERGE INTO {table} AS t USING (SELECT 1 AS _k) AS s ON ({match}) WHEN NOT MATCHED THEN INSERT ({columnList}) VALUES ({valueList});";
        }

        var setClause = string.Join(", ", updateCols.Select(c => $"t.{c.Quoted} = {c.ValueSql}"));
        return $"MERGE INTO {table} AS t USING (SELECT 1 AS _k) AS s ON ({match}) WHEN MATCHED THEN UPDATE SET {setClause} WHEN NOT MATCHED THEN INSERT ({columnList}) VALUES ({valueList});";
    }
}

public sealed class SybaseDialect : MsSqlDialect
{
    public override string Name => "sybase";
    public override IReadOnlyList<string> Aliases => ["asa", "ase", "sybase_ase"];
    public override bool SupportsSequences => false;

    public override string GetCurrentUserQuery() => "SELECT suser_name()";

    protected override string? MapParsedDataType(string baseType, string? args, bool withTimeZone, bool isUnsigned) =>
        baseType switch
        {
            "TEXT" or "CLOB" or "LONGTEXT" or "MEDIUMTEXT" => "TEXT",
            "BLOB" or "BYTEA" or "LONGBLOB" => "IMAGE",
            "DATETIME" or "DATETIME2" or "TIMESTAMP" or "TIMESTAMPTZ" => "DATETIME",
            _ => base.MapParsedDataType(baseType, args, withTimeZone, isUnsigned)
        };

    protected override void AppendAutoIncrementClause(StringBuilder sb, ColumnConfig col)
    {
        sb.Append(" IDENTITY");
    }
}
