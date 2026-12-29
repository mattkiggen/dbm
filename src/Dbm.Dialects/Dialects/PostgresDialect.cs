using System.Text;
using Dbm.Core.Abstractions;
using Dbm.Core.Changes;
using Dbm.Core.Model;
using Dbm.Core.Sql;

namespace Dbm.Dialects.Dialects;

public class PostgresDialect : BaseSqlDialect
{
    public override string Name => "postgresql";
    public override IReadOnlyList<string> Aliases => ["postgres", "pg", "pgsql"];
    public override string DefaultSchemaName => "public";
    public override bool SupportsDdlTransactions => true;
    public override bool SupportsSchemas => true;
    public override bool SupportsSequences => true;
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

    public override string? GenerateSetDefaultSchemaSql(string schemaName) =>
        string.IsNullOrWhiteSpace(schemaName)
            ? null
            : $"SET search_path TO {QuoteIdentifier(schemaName)}, public";

    protected override bool SupportsCreateTableIfNotExists => true;
    protected override bool SupportsDropTableIfExists => false;
    protected override bool SupportsDropViewIfExists => true;
    protected override bool SupportsCreateOrReplaceView => true;
    protected override bool SupportsCommentOn => true;
    protected override bool SupportsDeferrableConstraints => true;

    public override string GetCurrentTimestampExpression() => "NOW()";
    public override string GetCurrentUserQuery() => "SELECT CURRENT_USER";

    protected override string? MapParsedDataType(string baseType, string? args, bool withTimeZone, bool isUnsigned) =>
        baseType switch
        {
            "BOOLEAN" or "BOOL" or "BIT" => "BOOLEAN",
            "TINYINT" => "SMALLINT",
            "SMALLINT" or "INT2" => "SMALLINT",
            "SMALLSERIAL" => "SMALLSERIAL",
            "INT" or "INTEGER" or "INT4" or "MEDIUMINT" => "INTEGER",
            "SERIAL" => "SERIAL",
            "BIGINT" or "INT8" => "BIGINT",
            "BIGSERIAL" => "BIGSERIAL",
            "FLOAT" or "FLOAT4" or "REAL" => "REAL",
            "DOUBLE" or "DOUBLE PRECISION" or "FLOAT8" => "DOUBLE PRECISION",
            "DECIMAL" or "NUMERIC" or "NUMBER" => args is not null ? $"NUMERIC({args})" : "NUMERIC",
            "CURRENCY" or "MONEY" => "NUMERIC(19, 4)",
            "CHAR" or "CHARACTER" or "NCHAR" => args is not null ? $"CHAR({args})" : "CHAR(1)",
            "VARCHAR" or "CHARACTER VARYING" or "VARCHAR2" or "NVARCHAR" or "NVARCHAR2" => args is not null ? $"VARCHAR({args})" : "VARCHAR(255)",
            "TEXT" or "LONGTEXT" or "MEDIUMTEXT" or "TINYTEXT" or "LONGVARCHAR" or "CLOB" or "NCLOB" or "NTEXT" => "TEXT",
            "BLOB" or "LONGBLOB" or "MEDIUMBLOB" or "TINYBLOB" or "BYTEA" or "IMAGE" or "LONGVARBINARY" or "BINARY" or "VARBINARY" => "BYTEA",
            "DATE" => "DATE",
            "TIME" => args is not null ? $"TIME({args})" : "TIME",
            "DATETIME" or "DATETIME2" or "TIMESTAMP" or "TIMESTAMP_NTZ" or "SMALLDATETIME" =>
                withTimeZone ? FormatTimestampWithTimeZone(args) : FormatTimestamp(args),
            "TIMESTAMPTZ" or "TIMESTAMP_TZ" or "DATETIMEOFFSET" => FormatTimestampWithTimeZone(args),
            "UUID" or "UNIQUEIDENTIFIER" or "GUID" => "UUID",
            "JSON" => "JSON",
            "JSONB" => "JSONB",
            "XML" or "XMLTYPE" => "XML",
            _ => base.MapParsedDataType(baseType, args, withTimeZone, isUnsigned)
        };

    protected override string FormatTimestamp(string? args) =>
        args is not null ? $"TIMESTAMP({args}) WITHOUT TIME ZONE" : "TIMESTAMP WITHOUT TIME ZONE";

    protected override string FormatTimestampWithTimeZone(string? args) =>
        args is not null ? $"TIMESTAMPTZ({args})" : "TIMESTAMPTZ";

    public override string FormatBlobLiteral(byte[] bytes) => $"'\\x{Sql.SqlDialectHelpers.ToHexString(bytes)}'::bytea";

    public override string FormatSequenceNextValue(string sequenceName, SqlGenerationContext? context = null)
    {
        var q = context?.QuotingStrategy ?? ObjectQuotingStrategy.Legacy;
        return $"nextval('{QuoteQualifiedSequence(sequenceName, q)}')";
    }

    public override string FormatSequenceCurrentValue(string sequenceName, SqlGenerationContext? context = null)
    {
        var q = context?.QuotingStrategy ?? ObjectQuotingStrategy.Legacy;
        return $"currval('{QuoteQualifiedSequence(sequenceName, q)}')";
    }

    protected override void AppendAutoIncrementClause(StringBuilder sb, ColumnConfig col)
    {
        var genType = col.GenerationType?.Trim().ToUpperInvariant() == "ALWAYS" ? "ALWAYS" : "BY DEFAULT";
        sb.Append($" GENERATED {genType} AS IDENTITY");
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

    protected override IReadOnlyList<SqlStatement> GenerateModifyDataType(ModifyDataTypeChange change, SqlGenerationContext context)
    {
        var q = context.QuotingStrategy;
        var table = FormatQualifiedObject(change.CatalogName, change.SchemaName, change.TableName, context);
        var col = QuoteIdentifier(change.ColumnName, q);
        var targetType = MapDataType(change.NewDataType);
        return [new SqlStatement($"ALTER TABLE {table} ALTER COLUMN {col} TYPE {targetType} USING ({col}::{targetType})")];
    }

    protected override IReadOnlyList<SqlStatement> GenerateAddAutoIncrement(AddAutoIncrementChange change, SqlGenerationContext context)
    {
        var q = context.QuotingStrategy;
        var table = FormatQualifiedObject(change.CatalogName, change.SchemaName, change.TableName, context);
        var col = QuoteIdentifier(change.ColumnName, q);
        var genType = change.GenerationType?.Trim().ToUpperInvariant() == "ALWAYS" ? "ALWAYS" : "BY DEFAULT";
        var sb = new StringBuilder();
        sb.Append($"ALTER TABLE {table} ALTER COLUMN {col} ADD GENERATED {genType} AS IDENTITY");
        var options = new List<string>(2);
        if (change.StartWith.HasValue)
        {
            options.Add($"START WITH {change.StartWith.Value}");
        }

        if (change.IncrementBy.HasValue)
        {
            options.Add($"INCREMENT BY {change.IncrementBy.Value}");
        }

        if (options.Count > 0)
        {
            sb.Append($" ({string.Join(' ', options)})");
        }

        return [new SqlStatement(sb.ToString())];
    }

    protected override IReadOnlyList<SqlStatement> GenerateDropIndex(DropIndexChange change, SqlGenerationContext context)
    {
        var idx = FormatQualifiedObject(change.CatalogName, change.SchemaName, change.IndexName, context);
        return [new SqlStatement($"DROP INDEX {idx}")];
    }

    protected override IReadOnlyList<SqlStatement> GenerateDropProcedure(DropProcedureChange change, SqlGenerationContext context)
    {
        var name = FormatQualifiedObject(change.CatalogName, change.SchemaName, change.ProcedureName, context);
        return [new SqlStatement($"DROP PROCEDURE IF EXISTS {name}")];
    }

    protected override IReadOnlyList<SqlStatement> GenerateDropTrigger(DropTriggerChange change, SqlGenerationContext context)
    {
        var name = FormatQualifiedObject(change.CatalogName, change.SchemaName, change.TriggerName, context);
        if (!string.IsNullOrWhiteSpace(change.TableName))
        {
            var table = FormatQualifiedObject(change.CatalogName, change.SchemaName, change.TableName, context);
            return [new SqlStatement($"DROP TRIGGER IF EXISTS {QuoteIdentifier(change.TriggerName, context.QuotingStrategy)} ON {table}")];
        }

        return [new SqlStatement($"DROP TRIGGER IF EXISTS {name}")];
    }

    protected override IReadOnlyList<SqlStatement> GenerateDropFunction(DropFunctionChange change, SqlGenerationContext context)
    {
        var name = FormatQualifiedObject(change.CatalogName, change.SchemaName, change.FunctionName, context);
        return [new SqlStatement($"DROP FUNCTION IF EXISTS {name}")];
    }
}

public sealed class CockroachDbDialect : PostgresDialect
{
    public override string Name => "cockroachdb";
    public override IReadOnlyList<string> Aliases => ["cockroach", "crdb"];

    protected override string? MapParsedDataType(string baseType, string? args, bool withTimeZone, bool isUnsigned) =>
        baseType switch
        {
            "INT" or "INTEGER" or "INT4" or "BIGINT" or "INT8" or "SERIAL" or "BIGSERIAL" => "INT8",
            "TEXT" or "CLOB" or "NCLOB" or "LONGTEXT" => "STRING",
            _ => base.MapParsedDataType(baseType, args, withTimeZone, isUnsigned)
        };

    protected override IReadOnlyList<SqlStatement> GenerateDropIndex(DropIndexChange change, SqlGenerationContext context)
    {
        var idx = FormatQualifiedObject(change.CatalogName, change.SchemaName, change.IndexName, context);
        return [new SqlStatement($"DROP INDEX {idx} CASCADE")];
    }
}
