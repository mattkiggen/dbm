using System.Text;
using Dbm.Core.Abstractions;
using Dbm.Core.Changes;
using Dbm.Core.Model;
using Dbm.Core.Sql;

namespace Dbm.Dialects.Dialects;

public sealed class H2Dialect : BaseSqlDialect
{
    public override string Name => "h2";
    public override string DefaultSchemaName => "PUBLIC";
    public override bool SupportsDdlTransactions => false;
    public override bool SupportsSchemas => true;
    public override bool SupportsSequences => true;
    public override bool SupportsSavepoints => true;
    public override int MaxBatchInsertRows => 250;
    protected override bool SupportsSequenceDataType => false;

    public override string GetCurrentTimestampExpression() => "CURRENT_TIMESTAMP";
    public override string GetCurrentUserQuery() => "SELECT USER()";

    public override string? GenerateSetDefaultSchemaSql(string schemaName) =>
        string.IsNullOrWhiteSpace(schemaName) ? null : $"SET SCHEMA {QuoteIdentifier(schemaName)}";

    protected override string? MapParsedDataType(string baseType, string? args, bool withTimeZone, bool isUnsigned) =>
        baseType switch
        {
            "TEXT" or "LONGTEXT" or "MEDIUMTEXT" or "TINYTEXT" or "CLOB" => "CLOB",
            "BLOB" or "BYTEA" or "LONGBLOB" or "MEDIUMBLOB" or "IMAGE" => "BLOB",
            "UUID" or "UNIQUEIDENTIFIER" or "GUID" => "UUID",
            "JSON" or "JSONB" => "JSON",
            _ => base.MapParsedDataType(baseType, args, withTimeZone, isUnsigned)
        };
}

public sealed class HsqlDbDialect : BaseSqlDialect
{
    public override string Name => "hsqldb";
    public override IReadOnlyList<string> Aliases => ["hsql"];
    public override string DefaultSchemaName => "PUBLIC";
    public override bool SupportsDdlTransactions => false;
    public override bool SupportsSchemas => true;
    public override bool SupportsSequences => true;
    public override bool SupportsSavepoints => true;

    public override string GetCurrentTimestampExpression() => "CURRENT_TIMESTAMP";
    public override string GetCurrentUserQuery() => "SELECT CURRENT_USER FROM INFORMATION_SCHEMA.SYSTEM_USERS";

    public override string? GenerateSetDefaultSchemaSql(string schemaName) =>
        string.IsNullOrWhiteSpace(schemaName) ? null : $"SET SCHEMA {QuoteIdentifier(schemaName)}";

    protected override string? MapParsedDataType(string baseType, string? args, bool withTimeZone, bool isUnsigned) =>
        baseType switch
        {
            "TEXT" or "LONGTEXT" or "CLOB" => "LONGVARCHAR",
            "BLOB" or "BYTEA" or "LONGBLOB" => "LONGVARBINARY",
            _ => base.MapParsedDataType(baseType, args, withTimeZone, isUnsigned)
        };
}

public sealed class DerbyDialect : BaseSqlDialect
{
    public override string Name => "derby";
    public override IReadOnlyList<string> Aliases => ["apache_derby"];
    public override string DefaultSchemaName => "APP";
    public override bool SupportsDdlTransactions => true;
    public override bool SupportsSchemas => true;
    public override bool SupportsSequences => true;
    protected override bool SupportsCreateTableIfNotExists => false;
    protected override bool SupportsDropViewIfExists => false;
    protected override bool SupportsCreateOrReplaceView => false;
    protected override bool SupportsCommentOn => false;
    protected override bool SupportsDeferrableConstraints => false;

    public override string GetCurrentTimestampExpression() => "CURRENT_TIMESTAMP";
    public override string GetCurrentUserQuery() => "VALUES CURRENT_USER";

    public override string? GenerateSetDefaultSchemaSql(string schemaName) =>
        string.IsNullOrWhiteSpace(schemaName) ? null : $"SET SCHEMA {QuoteIdentifier(schemaName)}";

    protected override IReadOnlyList<SqlStatement> GenerateRenameTable(RenameTableChange change, SqlGenerationContext context)
    {
        var oldTable = FormatQualifiedObject(change.CatalogName, change.SchemaName, change.OldTableName, context);
        var newTable = QuoteIdentifier(change.NewTableName, context.QuotingStrategy);
        return [new SqlStatement($"RENAME TABLE {oldTable} TO {newTable}")];
    }

    protected override IReadOnlyList<SqlStatement> GenerateRenameColumn(RenameColumnChange change, SqlGenerationContext context)
    {
        var q = context.QuotingStrategy;
        var table = FormatQualifiedObject(change.CatalogName, change.SchemaName, change.TableName, context);
        return [new SqlStatement($"RENAME COLUMN {table}.{QuoteIdentifier(change.OldColumnName, q)} TO {QuoteIdentifier(change.NewColumnName, q)}")];
    }
}

public sealed class Db2Dialect : BaseSqlDialect
{
    public override string Name => "db2";
    public override IReadOnlyList<string> Aliases => ["db2i", "db2z"];
    public override string DefaultSchemaName => string.Empty;
    public override bool SupportsDdlTransactions => true;
    public override bool SupportsSchemas => true;
    public override bool SupportsSequences => true;
    public override bool SupportsSavepoints => true;
    protected override bool SupportsCreateTableIfNotExists => false;
    protected override bool SupportsDropViewIfExists => false;
    protected override bool SupportsDeferrableConstraints => false;

    public override string GetCurrentTimestampExpression() => "CURRENT TIMESTAMP";
    public override string GetCurrentUserQuery() => "SELECT CURRENT USER FROM SYSIBM.SYSDUMMY1";

    public override string? GenerateSetDefaultSchemaSql(string schemaName) =>
        string.IsNullOrWhiteSpace(schemaName) ? null : $"SET SCHEMA {QuoteIdentifier(schemaName)}";

    public override string FormatBooleanLiteral(bool value) => value ? "1" : "0";

    protected override string? MapParsedDataType(string baseType, string? args, bool withTimeZone, bool isUnsigned) =>
        baseType switch
        {
            "BOOLEAN" or "BOOL" or "BIT" => "SMALLINT",
            "TEXT" or "LONGTEXT" or "MEDIUMTEXT" or "CLOB" => "CLOB",
            "BLOB" or "BYTEA" or "LONGBLOB" => "BLOB",
            _ => base.MapParsedDataType(baseType, args, withTimeZone, isUnsigned)
        };
}

public sealed class InformixDialect : BaseSqlDialect
{
    public override string Name => "informix";
    public override string DefaultSchemaName => string.Empty;
    public override bool SupportsDdlTransactions => true;
    public override bool SupportsSchemas => true;
    public override bool SupportsSequences => true;
    protected override bool SupportsCreateTableIfNotExists => false;
    protected override bool SupportsCommentOn => false;
    protected override bool SupportsSequenceDataType => false;

    public override string GetCurrentTimestampExpression() => "CURRENT YEAR TO FRACTION";
    public override string GetCurrentUserQuery() => "SELECT USER FROM systables WHERE tabid = 1";

    protected override string? MapParsedDataType(string baseType, string? args, bool withTimeZone, bool isUnsigned) =>
        baseType switch
        {
            "TEXT" or "LONGTEXT" or "CLOB" => "TEXT",
            "BLOB" or "BYTEA" or "LONGBLOB" => "BYTE",
            "DATETIME" or "DATETIME2" or "TIMESTAMP" or "TIMESTAMPTZ" => "DATETIME YEAR TO FRACTION(3)",
            "VARCHAR" or "NVARCHAR" or "VARCHAR2" => args is not null ? $"LVARCHAR({args})" : "LVARCHAR(255)",
            _ => base.MapParsedDataType(baseType, args, withTimeZone, isUnsigned)
        };

    protected override void AppendAutoIncrementClause(StringBuilder sb, ColumnConfig col)
    {
        sb.Append(" SERIAL");
    }
}

public sealed class FirebirdDialect : BaseSqlDialect
{
    public override string Name => "firebird";
    public override IReadOnlyList<string> Aliases => ["fb"];
    public override string DefaultSchemaName => string.Empty;
    public override bool SupportsDdlTransactions => true;
    public override bool SupportsSchemas => false;
    public override bool SupportsSequences => true;
    public override bool SupportsSavepoints => true;
    protected override bool SupportsCreateTableIfNotExists => false;
    protected override bool SupportsDropViewIfExists => false;
    protected override bool SupportsSequenceDataType => false;
    protected override bool SupportsDeferrableConstraints => false;

    public override string GetCurrentTimestampExpression() => "CURRENT_TIMESTAMP";
    public override string GetCurrentUserQuery() => "SELECT CURRENT_USER FROM RDB$DATABASE";

    protected override string? MapParsedDataType(string baseType, string? args, bool withTimeZone, bool isUnsigned) =>
        baseType switch
        {
            "TEXT" or "LONGTEXT" or "CLOB" => "BLOB SUB_TYPE TEXT",
            "BLOB" or "BYTEA" or "LONGBLOB" => "BLOB",
            _ => base.MapParsedDataType(baseType, args, withTimeZone, isUnsigned)
        };

    protected override IReadOnlyList<SqlStatement> GenerateModifyDataType(ModifyDataTypeChange change, SqlGenerationContext context)
    {
        var q = context.QuotingStrategy;
        var table = FormatQualifiedObject(change.CatalogName, change.SchemaName, change.TableName, context);
        return [new SqlStatement($"ALTER TABLE {table} ALTER {QuoteIdentifier(change.ColumnName, q)} TYPE {MapDataType(change.NewDataType)}")];
    }
}

public sealed class SnowflakeDialect : BaseSqlDialect
{
    public override string Name => "snowflake";
    public override string DefaultSchemaName => "PUBLIC";
    public override bool SupportsDdlTransactions => false;
    public override bool SupportsSchemas => true;
    public override bool SupportsSequences => true;
    public override int MaxBatchInsertRows => 250;
    protected override bool SupportsSequenceDataType => false;
    protected override bool SupportsDeferrableConstraints => false;

    public override string GetCurrentTimestampExpression() => "CURRENT_TIMESTAMP()";
    public override string GetCurrentUserQuery() => "SELECT CURRENT_USER()";

    public override string? GenerateSetDefaultSchemaSql(string schemaName) =>
        string.IsNullOrWhiteSpace(schemaName) ? null : $"USE SCHEMA {QuoteIdentifier(schemaName)}";

    protected override string? MapParsedDataType(string baseType, string? args, bool withTimeZone, bool isUnsigned) =>
        baseType switch
        {
            "INT" or "INTEGER" or "BIGINT" or "SMALLINT" or "TINYINT" => "NUMBER(38, 0)",
            "DECIMAL" or "NUMERIC" or "NUMBER" => args is not null ? $"NUMBER({args})" : "NUMBER(38, 0)",
            "FLOAT" or "REAL" or "DOUBLE" or "DOUBLE PRECISION" => "FLOAT",
            "TEXT" or "CLOB" or "LONGTEXT" or "MEDIUMTEXT" => "VARCHAR",
            "BLOB" or "BYTEA" or "LONGBLOB" or "VARBINARY" => args is not null ? $"BINARY({args})" : "BINARY",
            "DATETIME" or "DATETIME2" or "TIMESTAMP" or "TIMESTAMP_NTZ" => args is not null ? $"TIMESTAMP_NTZ({args})" : "TIMESTAMP_NTZ",
            "TIMESTAMPTZ" or "TIMESTAMP_TZ" or "DATETIMEOFFSET" => args is not null ? $"TIMESTAMP_TZ({args})" : "TIMESTAMP_TZ",
            "JSON" or "JSONB" => "VARIANT",
            _ => base.MapParsedDataType(baseType, args, withTimeZone, isUnsigned)
        };

    protected override void AppendAutoIncrementClause(StringBuilder sb, ColumnConfig col)
    {
        var start = col.StartWith ?? 1;
        var inc = col.IncrementBy ?? 1;
        sb.Append($" AUTOINCREMENT START {start} INCREMENT {inc}");
    }
}

public sealed class DuckDbDialect : BaseSqlDialect
{
    public override string Name => "duckdb";
    public override string DefaultSchemaName => "main";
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
    protected override bool SupportsSequenceDataType => false;
    protected override bool SupportsCommentOn => true;
    protected override bool SupportsDeferrableConstraints => false;

    public override string GetCurrentTimestampExpression() => "CURRENT_TIMESTAMP";
    public override string GetCurrentUserQuery() => "SELECT current_user";

    protected override string? MapParsedDataType(string baseType, string? args, bool withTimeZone, bool isUnsigned) =>
        baseType switch
        {
            "BOOLEAN" or "BOOL" or "BIT" => "BOOLEAN",
            "TINYINT" => "TINYINT",
            "SMALLINT" or "INT2" => "SMALLINT",
            "INT" or "INTEGER" or "INT4" => "INTEGER",
            "BIGINT" or "INT8" => "BIGINT",
            "FLOAT" or "FLOAT4" or "REAL" => "REAL",
            "DOUBLE" or "DOUBLE PRECISION" or "FLOAT8" => "DOUBLE",
            "DECIMAL" or "NUMERIC" or "NUMBER" => args is not null ? $"DECIMAL({args})" : "DECIMAL",
            "TEXT" or "CLOB" or "LONGTEXT" or "MEDIUMTEXT" or "VARCHAR" or "NVARCHAR" or "VARCHAR2" => "VARCHAR",
            "BLOB" or "BYTEA" or "LONGBLOB" or "BINARY" or "VARBINARY" => "BLOB",
            "DATETIME" or "DATETIME2" or "TIMESTAMP" or "TIMESTAMP_NTZ" =>
                withTimeZone ? FormatTimestampWithTimeZone(args) : FormatTimestamp(args),
            "TIMESTAMPTZ" or "TIMESTAMP_TZ" or "DATETIMEOFFSET" => "TIMESTAMPTZ",
            "UUID" or "UNIQUEIDENTIFIER" or "GUID" => "UUID",
            "JSON" or "JSONB" => "JSON",
            _ => base.MapParsedDataType(baseType, args, withTimeZone, isUnsigned)
        };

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

    protected override IReadOnlyList<SqlStatement> GenerateModifyDataType(ModifyDataTypeChange change, SqlGenerationContext context)
    {
        var q = context.QuotingStrategy;
        var table = FormatQualifiedObject(change.CatalogName, change.SchemaName, change.TableName, context);
        return [new SqlStatement($"ALTER TABLE {table} ALTER COLUMN {QuoteIdentifier(change.ColumnName, q)} TYPE {MapDataType(change.NewDataType)}")];
    }
}
