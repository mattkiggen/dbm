using System.Text;
using Dbm.Core.Abstractions;
using Dbm.Core.Changes;
using Dbm.Core.Model;
using Dbm.Core.Sql;
using Dbm.Dialects.Sql;

namespace Dbm.Dialects.Dialects;

public sealed class OracleDialect : BaseSqlDialect
{
    public override string Name => "oracle";
    public override IReadOnlyList<string> Aliases => ["orcl"];
    public override string DefaultSchemaName => string.Empty;
    public override bool SupportsDdlTransactions => false;
    public override bool SupportsSchemas => true;
    public override bool SupportsSequences => true;
    public override bool SupportsSavepoints => true;

    public override string GenerateReleaseSavepointSql(string savepointName) => string.Empty;

    protected override bool SupportsCreateTableIfNotExists => false;
    protected override bool SupportsDropTableIfExists => false;
    protected override bool SupportsDropViewIfExists => false;
    protected override bool SupportsCreateOrReplaceView => true;
    protected override bool SupportsCommentOn => true;
    protected override bool SupportsDeferrableConstraints => true;
    protected override bool SupportsSequenceDataType => false;

    public override string GetCurrentTimestampExpression() => "SYSTIMESTAMP";
    public override string GetCurrentUserQuery() => "SELECT USER FROM DUAL";

    public override string? GenerateSetDefaultSchemaSql(string schemaName) =>
        string.IsNullOrWhiteSpace(schemaName) ? null : $"ALTER SESSION SET CURRENT_SCHEMA = {QuoteIdentifier(schemaName)}";

    protected override string? MapParsedDataType(string baseType, string? args, bool withTimeZone, bool isUnsigned) =>
        baseType switch
        {
            "BOOLEAN" or "BOOL" or "BIT" => "NUMBER(1)",
            "TINYINT" => "NUMBER(3)",
            "SMALLINT" or "INT2" or "SMALLSERIAL" => "NUMBER(5)",
            "INT" or "INTEGER" or "INT4" or "MEDIUMINT" or "SERIAL" => "INTEGER",
            "BIGINT" or "INT8" or "BIGSERIAL" => "NUMBER(19)",
            "FLOAT" or "FLOAT4" => args is not null ? $"FLOAT({args})" : "FLOAT",
            "REAL" => "REAL",
            "DOUBLE" or "DOUBLE PRECISION" or "FLOAT8" => "DOUBLE PRECISION",
            "DECIMAL" or "NUMERIC" or "NUMBER" => args is not null ? $"NUMBER({args})" : "NUMBER",
            "CURRENCY" or "MONEY" => "NUMBER(19, 4)",
            "CHAR" or "CHARACTER" => args is not null ? $"CHAR({args})" : "CHAR(1)",
            "NCHAR" => args is not null ? $"NCHAR({args})" : "NCHAR(1)",
            "VARCHAR" or "CHARACTER VARYING" or "VARCHAR2" => args is not null ? $"VARCHAR2({args})" : "VARCHAR2(255)",
            "NVARCHAR" or "NVARCHAR2" => args is not null ? $"NVARCHAR2({args})" : "NVARCHAR2(255)",
            "TEXT" or "LONGTEXT" or "MEDIUMTEXT" or "TINYTEXT" or "LONGVARCHAR" or "CLOB" => "CLOB",
            "NCLOB" or "NTEXT" => "NCLOB",
            "BLOB" or "LONGBLOB" or "MEDIUMBLOB" or "TINYBLOB" or "BYTEA" or "IMAGE" or "LONGVARBINARY" => "BLOB",
            "BINARY" or "VARBINARY" => args is not null ? $"RAW({args})" : "BLOB",
            "DATE" => "DATE",
            "TIME" => "DATE",
            "DATETIME" or "DATETIME2" or "TIMESTAMP" or "TIMESTAMP_NTZ" or "SMALLDATETIME" =>
                withTimeZone ? FormatTimestampWithTimeZone(args) : FormatTimestamp(args),
            "TIMESTAMPTZ" or "TIMESTAMP_TZ" or "DATETIMEOFFSET" => FormatTimestampWithTimeZone(args),
            "UUID" or "UNIQUEIDENTIFIER" or "GUID" => "RAW(16)",
            "JSON" or "JSONB" => "CLOB",
            "XML" or "XMLTYPE" => "XMLTYPE",
            _ => base.MapParsedDataType(baseType, args, withTimeZone, isUnsigned)
        };

    public override string FormatBooleanLiteral(bool value) => value ? "1" : "0";
    public override string FormatBlobLiteral(byte[] bytes) => $"HEXTORAW('{SqlDialectHelpers.ToHexString(bytes)}')";

    public override string FormatDateLiteral(string value)
    {
        if (SqlDialectHelpers.IsNullOrFunctionToken(value))
        {
            return value.Trim();
        }

        var norm = SqlDialectHelpers.NormalizeDateTimeString(value);
        return norm.Contains(':', StringComparison.Ordinal)
            ? $"TO_TIMESTAMP('{norm}', 'YYYY-MM-DD HH24:MI:SS')"
            : $"TO_DATE('{norm}', 'YYYY-MM-DD')";
    }

    public override string FormatSequenceNextValue(string sequenceName, SqlGenerationContext? context = null)
    {
        var q = context?.QuotingStrategy ?? ObjectQuotingStrategy.Legacy;
        return $"{QuoteQualifiedSequence(sequenceName, q)}.NEXTVAL";
    }

    public override string FormatSequenceCurrentValue(string sequenceName, SqlGenerationContext? context = null)
    {
        var q = context?.QuotingStrategy ?? ObjectQuotingStrategy.Legacy;
        return $"{QuoteQualifiedSequence(sequenceName, q)}.CURRVAL";
    }

    protected override void AppendAutoIncrementClause(StringBuilder sb, ColumnConfig col)
    {
        var genType = col.GenerationType?.Trim().ToUpperInvariant() == "ALWAYS" ? "ALWAYS" : "BY DEFAULT";
        var onNull = col.DefaultOnNull == true && genType == "BY DEFAULT" ? " ON NULL" : string.Empty;
        sb.Append($" GENERATED {genType}{onNull} AS IDENTITY");
        var options = new List<string>(2);
        if (col.StartWith.HasValue)
        {
            options.Add($"START WITH {col.StartWith.Value}");
        }

        if (col.IncrementBy.HasValue)
        {
            options.Add($"INCREMENT BY {col.IncrementBy.Value}");
        }

        if (options.Count > 0)
        {
            sb.Append($" ({string.Join(' ', options)})");
        }
    }

    protected override IReadOnlyList<SqlStatement> GenerateDropTable(DropTableChange change, SqlGenerationContext context)
    {
        var table = FormatQualifiedObject(change.CatalogName, change.SchemaName, change.TableName, context);
        var cascade = change.CascadeConstraints == true ? " CASCADE CONSTRAINTS" : string.Empty;
        return [new SqlStatement($"DROP TABLE {table}{cascade}")];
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

            if (!string.IsNullOrEmpty(col.Remarks))
            {
                statements.AddRange(GenerateSetColumnRemarks(new SetColumnRemarksChange
                {
                    CatalogName = change.CatalogName,
                    SchemaName = change.SchemaName,
                    TableName = change.TableName,
                    ColumnName = col.Name,
                    Remarks = col.Remarks
                }, context));
            }
        }

        return statements;
    }

    protected override IReadOnlyList<SqlStatement> GenerateModifyDataType(ModifyDataTypeChange change, SqlGenerationContext context)
    {
        var q = context.QuotingStrategy;
        var table = FormatQualifiedObject(change.CatalogName, change.SchemaName, change.TableName, context);
        return [new SqlStatement($"ALTER TABLE {table} MODIFY {QuoteIdentifier(change.ColumnName, q)} {MapDataType(change.NewDataType)}")];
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
        return [new SqlStatement($"ALTER TABLE {table} MODIFY {QuoteIdentifier(change.ColumnName, q)} DEFAULT {expr}")];
    }

    protected override IReadOnlyList<SqlStatement> GenerateDropDefaultValue(DropDefaultValueChange change, SqlGenerationContext context)
    {
        var q = context.QuotingStrategy;
        var table = FormatQualifiedObject(change.CatalogName, change.SchemaName, change.TableName, context);
        return [new SqlStatement($"ALTER TABLE {table} MODIFY {QuoteIdentifier(change.ColumnName, q)} DEFAULT NULL")];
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

        statements.Add(new SqlStatement($"ALTER TABLE {table} MODIFY {col} NOT NULL"));
        return statements;
    }

    protected override IReadOnlyList<SqlStatement> GenerateDropNotNullConstraint(DropNotNullConstraintChange change, SqlGenerationContext context)
    {
        var q = context.QuotingStrategy;
        var table = FormatQualifiedObject(change.CatalogName, change.SchemaName, change.TableName, context);
        return [new SqlStatement($"ALTER TABLE {table} MODIFY {QuoteIdentifier(change.ColumnName, q)} NULL")];
    }

    protected override IReadOnlyList<SqlStatement> GenerateRenameView(RenameViewChange change, SqlGenerationContext context)
    {
        var q = context.QuotingStrategy;
        return [new SqlStatement($"RENAME {QuoteIdentifier(change.OldViewName, q)} TO {QuoteIdentifier(change.NewViewName, q)}")];
    }

    protected override IReadOnlyList<SqlStatement> GenerateRenameSequence(RenameSequenceChange change, SqlGenerationContext context)
    {
        var q = context.QuotingStrategy;
        return [new SqlStatement($"RENAME {QuoteIdentifier(change.OldSequenceName, q)} TO {QuoteIdentifier(change.NewSequenceName, q)}")];
    }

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
            return $"MERGE INTO {table} t USING (SELECT 1 AS k FROM DUAL) s ON ({match}) WHEN NOT MATCHED THEN INSERT ({columnList}) VALUES ({valueList})";
        }

        var setClause = string.Join(", ", updateCols.Select(c => $"t.{c.Quoted} = {c.ValueSql}"));
        return $"MERGE INTO {table} t USING (SELECT 1 AS k FROM DUAL) s ON ({match}) WHEN MATCHED THEN UPDATE SET {setClause} WHEN NOT MATCHED THEN INSERT ({columnList}) VALUES ({valueList})";
    }
}
