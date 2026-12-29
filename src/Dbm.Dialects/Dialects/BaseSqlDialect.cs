using System.Globalization;
using System.Text;
using Dbm.Core.Abstractions;
using Dbm.Core.Changes;
using Dbm.Core.Exceptions;
using Dbm.Core.Model;
using Dbm.Core.Sql;
using Dbm.Dialects.Quoting;
using Dbm.Dialects.Sql;

namespace Dbm.Dialects.Dialects;

/// <summary>
/// Base SQL dialect implementing SQL generation for all 57 <see cref="ChangeBase"/> types,
/// Liquibase datatype mapping, quoting strategies, default/value formatting, and tracking tables.
/// </summary>
public abstract class BaseSqlDialect : IDatabaseDialect
{
    public abstract string Name { get; }
    public virtual IReadOnlyList<string> Aliases => [];
    public virtual string DefaultSchemaName => string.Empty;
    public virtual bool SupportsDdlTransactions => false;
    public virtual bool SupportsSchemas => true;
    public virtual bool SupportsSequences => true;

    protected virtual string IdentifierQuoteStart => "\"";
    protected virtual string IdentifierQuoteEnd => "\"";
    protected virtual string IdentifierQuoteEscape => "\"\"";

    protected virtual bool SupportsCreateTableIfNotExists => true;
    protected virtual bool SupportsDropTableIfExists => false;
    protected virtual bool SupportsDropViewIfExists => true;
    protected virtual bool SupportsCreateOrReplaceView => true;
    protected virtual bool SupportsCommentOn => true;
    protected virtual bool SupportsDeferrableConstraints => true;
    protected virtual bool SupportsSequenceDataType => true;
    protected virtual bool SupportsAlterColumnSetNotNull => true;
    protected virtual bool SupportsDropIndexOnTable => false;

    public virtual bool SupportsSavepoints => false;
    public virtual string GenerateSavepointSql(string savepointName) => $"SAVEPOINT {savepointName}";
    public virtual string GenerateReleaseSavepointSql(string savepointName) => $"RELEASE SAVEPOINT {savepointName}";
    public virtual string GenerateRollbackToSavepointSql(string savepointName) => $"ROLLBACK TO SAVEPOINT {savepointName}";
    public virtual int MaxBatchInsertRows => 1;
    public virtual bool SupportsNativeUpsert => false;

    public virtual string? GenerateUpsertSql(
        string qualifiedTable,
        IReadOnlyList<string> allQuotedColumns,
        IReadOnlyList<string> pkQuotedColumns,
        IReadOnlyList<string> updateQuotedColumns,
        IReadOnlyList<string> valuePlaceholders) => null;

    public virtual string? GenerateSetDefaultSchemaSql(string schemaName) => null;

    protected static void AppendJoined(StringBuilder sb, IReadOnlyList<string> items)
    {
        for (var i = 0; i < items.Count; i++)
        {
            if (i > 0)
            {
                sb.Append(", ");
            }

            sb.Append(items[i]);
        }
    }

    protected static string BuildOnConflictUpsertSql(
        string qualifiedTable,
        IReadOnlyList<string> allQuotedColumns,
        IReadOnlyList<string> pkQuotedColumns,
        IReadOnlyList<string> updateQuotedColumns,
        IReadOnlyList<string> valuePlaceholders)
    {
        var sb = new StringBuilder(128 + qualifiedTable.Length);
        sb.Append("INSERT INTO ");
        sb.Append(qualifiedTable);
        sb.Append(" (");
        AppendJoined(sb, allQuotedColumns);
        sb.Append(") VALUES (");
        AppendJoined(sb, valuePlaceholders);
        sb.Append(") ON CONFLICT (");
        AppendJoined(sb, pkQuotedColumns);
        if (updateQuotedColumns.Count == 0)
        {
            sb.Append(") DO NOTHING");
        }
        else
        {
            sb.Append(") DO UPDATE SET ");
            for (var i = 0; i < updateQuotedColumns.Count; i++)
            {
                if (i > 0)
                {
                    sb.Append(", ");
                }

                var col = updateQuotedColumns[i];
                sb.Append(col);
                sb.Append(" = EXCLUDED.");
                sb.Append(col);
            }
        }

        return sb.ToString();
    }

    public virtual string GetCurrentTimestampExpression() => "CURRENT_TIMESTAMP";
    public virtual string GetCurrentUserQuery() => "SELECT CURRENT_USER";

    public virtual string QuoteIdentifier(string identifier, ObjectQuotingStrategy strategy = ObjectQuotingStrategy.Legacy)
    {
        if (string.IsNullOrEmpty(identifier))
        {
            return identifier;
        }

        // Preserve already-quoted identifiers.
        if (identifier.Length >= 2 &&
            identifier.StartsWith(IdentifierQuoteStart, StringComparison.Ordinal) &&
            identifier.EndsWith(IdentifierQuoteEnd, StringComparison.Ordinal))
        {
            return identifier;
        }

        var shouldQuote = strategy switch
        {
            ObjectQuotingStrategy.QuoteAllObjects => true,
            ObjectQuotingStrategy.QuoteOnlyReservedWords =>
                ReservedWords.IsReservedWord(identifier) || !ReservedWords.IsSimpleIdentifier(identifier),
            _ => !ReservedWords.IsSimpleIdentifier(identifier)
        };

        if (!shouldQuote)
        {
            return identifier;
        }

        var escaped = identifier.IndexOf(IdentifierQuoteEnd, StringComparison.Ordinal) < 0
            ? identifier
            : identifier.Replace(IdentifierQuoteEnd, IdentifierQuoteEscape, StringComparison.Ordinal);
        return string.Concat(IdentifierQuoteStart, escaped, IdentifierQuoteEnd);
    }

    public virtual string FormatTableName(
        string? catalogName,
        string? schemaName,
        string tableName,
        ObjectQuotingStrategy strategy = ObjectQuotingStrategy.Legacy)
    {
        var quotedTable = QuoteIdentifier(tableName, strategy);
        if (!SupportsSchemas || string.IsNullOrWhiteSpace(schemaName))
        {
            return quotedTable;
        }

        var quotedSchema = QuoteIdentifier(schemaName, strategy);
        if (string.IsNullOrWhiteSpace(catalogName))
        {
            return string.Concat(quotedSchema, ".", quotedTable);
        }

        return string.Concat(QuoteIdentifier(catalogName, strategy), ".", quotedSchema, ".", quotedTable);
    }

    protected string FormatQualifiedObject(
        string? catalogName,
        string? schemaName,
        string objectName,
        SqlGenerationContext context)
    {
        var effectiveCatalog = string.IsNullOrWhiteSpace(catalogName) ? context.DefaultCatalogName : catalogName;
        var effectiveSchema = string.IsNullOrWhiteSpace(schemaName) ? context.DefaultSchemaName : schemaName;
        return FormatTableName(effectiveCatalog, effectiveSchema, objectName, context.QuotingStrategy);
    }

    public virtual string MapDataType(string genericType)
    {
        if (string.IsNullOrWhiteSpace(genericType))
        {
            return genericType;
        }

        var (baseType, args, withTz, isUnsigned) = SqlDialectHelpers.ParseDataType(genericType);
        var mapped = MapParsedDataType(baseType, args, withTz, isUnsigned);
        return mapped ?? genericType.Trim();
    }

    protected virtual string? MapParsedDataType(string baseType, string? args, bool withTimeZone, bool isUnsigned)
    {
        var unsignedSuffix = isUnsigned ? " UNSIGNED" : string.Empty;
        return baseType switch
        {
            "BOOLEAN" or "BOOL" or "BIT" => "BOOLEAN",
            "TINYINT" => "SMALLINT" + unsignedSuffix,
            "SMALLINT" or "INT2" or "SMALLSERIAL" => "SMALLINT" + unsignedSuffix,
            "INT" or "INTEGER" or "INT4" or "MEDIUMINT" or "SERIAL" => "INT" + unsignedSuffix,
            "BIGINT" or "INT8" or "BIGSERIAL" => "BIGINT" + unsignedSuffix,
            "FLOAT" or "FLOAT4" or "REAL" => args is not null ? $"FLOAT({args})" : "FLOAT",
            "DOUBLE" or "DOUBLE PRECISION" or "FLOAT8" => "DOUBLE PRECISION",
            "DECIMAL" or "NUMERIC" or "NUMBER" => args is not null ? $"DECIMAL({args})" : "DECIMAL",
            "CURRENCY" or "MONEY" => "DECIMAL(19, 4)",
            "CHAR" or "CHARACTER" => args is not null ? $"CHAR({args})" : "CHAR(1)",
            "NCHAR" => args is not null ? $"NCHAR({args})" : "NCHAR(1)",
            "VARCHAR" or "CHARACTER VARYING" or "VARCHAR2" => args is not null ? $"VARCHAR({args})" : "VARCHAR(255)",
            "NVARCHAR" or "NVARCHAR2" => args is not null ? $"VARCHAR({args})" : "VARCHAR(255)",
            "TEXT" or "LONGTEXT" or "MEDIUMTEXT" or "TINYTEXT" or "LONGVARCHAR" or "CLOB" => "CLOB",
            "NCLOB" or "NTEXT" => "NCLOB",
            "BLOB" or "LONGBLOB" or "MEDIUMBLOB" or "TINYBLOB" or "BYTEA" or "IMAGE" or "LONGVARBINARY" => "BLOB",
            "BINARY" => args is not null ? $"BINARY({args})" : "BINARY",
            "VARBINARY" => args is not null ? $"VARBINARY({args})" : "VARBINARY(255)",
            "DATE" => "DATE",
            "TIME" => args is not null ? $"TIME({args})" : "TIME",
            "DATETIME" or "DATETIME2" or "TIMESTAMP" or "TIMESTAMP_NTZ" or "SMALLDATETIME" =>
                withTimeZone ? FormatTimestampWithTimeZone(args) : FormatTimestamp(args),
            "TIMESTAMPTZ" or "TIMESTAMP_TZ" or "DATETIMEOFFSET" => FormatTimestampWithTimeZone(args),
            "UUID" or "UNIQUEIDENTIFIER" or "GUID" => "CHAR(36)",
            "JSON" or "JSONB" => "CLOB",
            "XML" or "XMLTYPE" => "CLOB",
            _ => null
        };
    }

    protected virtual string FormatTimestamp(string? args) =>
        args is not null ? $"TIMESTAMP({args})" : "TIMESTAMP";

    protected virtual string FormatTimestampWithTimeZone(string? args) =>
        args is not null ? $"TIMESTAMP({args}) WITH TIME ZONE" : "TIMESTAMP WITH TIME ZONE";

    public virtual string FormatBooleanLiteral(bool value) => value ? "TRUE" : "FALSE";

    public virtual string FormatBlobLiteral(byte[] bytes) => $"X'{SqlDialectHelpers.ToHexString(bytes)}'";

    public virtual string FormatDateLiteral(string value)
    {
        if (SqlDialectHelpers.IsNullOrFunctionToken(value))
        {
            return value.Trim();
        }

        return SqlDialectHelpers.QuoteStringLiteral(SqlDialectHelpers.NormalizeDateTimeString(value));
    }

    public virtual string FormatSequenceNextValue(string sequenceName, SqlGenerationContext? context = null)
    {
        var q = context?.QuotingStrategy ?? ObjectQuotingStrategy.Legacy;
        var name = QuoteQualifiedSequence(sequenceName, q);
        return $"NEXT VALUE FOR {name}";
    }

    public virtual string FormatSequenceCurrentValue(string sequenceName, SqlGenerationContext? context = null)
    {
        var q = context?.QuotingStrategy ?? ObjectQuotingStrategy.Legacy;
        var name = QuoteQualifiedSequence(sequenceName, q);
        return $"CURRENT VALUE FOR {name}";
    }

    protected string QuoteQualifiedSequence(string sequenceName, ObjectQuotingStrategy strategy)
    {
        var dot = sequenceName.LastIndexOf('.');
        if (dot >= 0)
        {
            var schema = sequenceName[..dot].Trim();
            var name = sequenceName[(dot + 1)..].Trim();
            return FormatTableName(null, schema, name, strategy);
        }

        return QuoteIdentifier(sequenceName.Trim(), strategy);
    }

    public virtual string FormatLiteral(object? value, LoadDataColumnType? columnType = null)
    {
        if (value is null || value == DBNull.Value)
        {
            return "NULL";
        }

        if (columnType == LoadDataColumnType.Computed && value is string computed)
        {
            return computed;
        }

        if (columnType == LoadDataColumnType.Sequence && value is string seq)
        {
            return FormatSequenceNextValue(seq);
        }

        if (value is bool b)
        {
            return FormatBooleanLiteral(b);
        }

        if (value is byte[] bytes)
        {
            return FormatBlobLiteral(bytes);
        }

        if (value is DateTime dt)
        {
            return SqlDialectHelpers.QuoteStringLiteral(dt.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture));
        }

        if (value is DateTimeOffset dto)
        {
            return SqlDialectHelpers.QuoteStringLiteral(dto.ToUniversalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture));
        }

        if (value is DateOnly d)
        {
            return SqlDialectHelpers.QuoteStringLiteral(d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        }

        if (value is TimeOnly t)
        {
            return SqlDialectHelpers.QuoteStringLiteral(t.ToString("HH:mm:ss", CultureInfo.InvariantCulture));
        }

        if (value is Guid g)
        {
            return SqlDialectHelpers.QuoteStringLiteral(g.ToString());
        }

        if (value is byte or sbyte or short or ushort or int or uint or long or ulong or float or double or decimal)
        {
            return SqlDialectHelpers.FormatNumber(value);
        }

        var str = Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty;

        return columnType switch
        {
            LoadDataColumnType.Numeric => str.Trim(),
            LoadDataColumnType.Boolean => FormatBooleanLiteral(ParseBoolean(str)),
            LoadDataColumnType.Date => FormatDateLiteral(str),
            LoadDataColumnType.Blob => str.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
                ? $"X'{str[2..]}'"
                : SqlDialectHelpers.QuoteStringLiteral(str),
            _ => SqlDialectHelpers.QuoteStringLiteral(str)
        };
    }

    protected static bool ParseBoolean(string value)
    {
        var t = value.Trim();
        return t.Equals("true", StringComparison.OrdinalIgnoreCase) ||
               t.Equals("1", StringComparison.Ordinal) ||
               t.Equals("t", StringComparison.OrdinalIgnoreCase) ||
               t.Equals("yes", StringComparison.OrdinalIgnoreCase) ||
               t.Equals("y", StringComparison.OrdinalIgnoreCase);
    }

    public virtual string FormatDefaultValue(
        string? defaultValue,
        string? defaultValueNumeric,
        bool? defaultValueBoolean,
        string? defaultValueDate,
        string? defaultValueComputed,
        string? defaultValueSequenceNext,
        SqlGenerationContext? context = null)
    {
        if (defaultValueComputed is not null)
        {
            return defaultValueComputed.Trim();
        }

        if (defaultValueSequenceNext is not null)
        {
            return FormatSequenceNextValue(defaultValueSequenceNext, context);
        }

        if (defaultValueBoolean.HasValue)
        {
            return FormatBooleanLiteral(defaultValueBoolean.Value);
        }

        if (defaultValueNumeric is not null)
        {
            return defaultValueNumeric.Trim();
        }

        if (defaultValueDate is not null)
        {
            return FormatDateLiteral(defaultValueDate);
        }

        if (defaultValue is not null)
        {
            return SqlDialectHelpers.QuoteStringLiteral(defaultValue);
        }

        return "NULL";
    }

    public virtual string FormatColumnValue(ColumnConfig column, SqlGenerationContext context)
    {
        if (column.ValueComputed is not null)
        {
            return column.ValueComputed.Trim();
        }

        if (column.ValueSequenceNext is not null)
        {
            return FormatSequenceNextValue(column.ValueSequenceNext, context);
        }

        if (column.ValueSequenceCurrent is not null)
        {
            return FormatSequenceCurrentValue(column.ValueSequenceCurrent, context);
        }

        if (column.ValueBoolean.HasValue)
        {
            return FormatBooleanLiteral(column.ValueBoolean.Value);
        }

        if (column.ValueNumeric is not null)
        {
            return column.ValueNumeric.Trim();
        }

        if (column.ValueDate is not null)
        {
            return FormatDateLiteral(column.ValueDate);
        }

        if (column.ValueBlobFile is not null)
        {
            var bytes = ReadBinaryResource(column.ValueBlobFile, context);
            return bytes is not null
                ? FormatBlobLiteral(bytes)
                : SqlDialectHelpers.QuoteStringLiteral(column.ValueBlobFile);
        }

        if (column.ValueClobFile is not null)
        {
            var text = ReadTextResource(column.ValueClobFile, column.Encoding, context);
            return text is not null
                ? SqlDialectHelpers.QuoteStringLiteral(text)
                : SqlDialectHelpers.QuoteStringLiteral(column.ValueClobFile);
        }

        if (column.Value is not null)
        {
            return SqlDialectHelpers.QuoteStringLiteral(column.Value);
        }

        return "NULL";
    }

    private static byte[]? ReadBinaryResource(string path, SqlGenerationContext context)
    {
        if (context.ResourceAccessor is null)
        {
            return null;
        }

        var resolved = !string.IsNullOrEmpty(context.ChangeLogPhysicalFilePath)
            ? context.ResourceAccessor.ResolveRelativePath(context.ChangeLogPhysicalFilePath, path)
            : path;

        var target = context.ResourceAccessor.Exists(resolved) ? resolved : path;
        if (!context.ResourceAccessor.Exists(target))
        {
            return null;
        }

        using var stream = context.ResourceAccessor.OpenRead(target);
        using var ms = new MemoryStream();
        stream.CopyTo(ms);
        return ms.ToArray();
    }

    private static string? ReadTextResource(string path, string? encodingName, SqlGenerationContext context)
    {
        if (context.ResourceAccessor is null)
        {
            return null;
        }

        var resolved = !string.IsNullOrEmpty(context.ChangeLogPhysicalFilePath)
            ? context.ResourceAccessor.ResolveRelativePath(context.ChangeLogPhysicalFilePath, path)
            : path;

        var target = context.ResourceAccessor.Exists(resolved) ? resolved : path;
        if (!context.ResourceAccessor.Exists(target))
        {
            return null;
        }

        var encoding = string.IsNullOrWhiteSpace(encodingName) ? Encoding.UTF8 : Encoding.GetEncoding(encodingName);
        return context.ResourceAccessor.ReadAllText(target, encoding);
    }

    public virtual IReadOnlyList<SqlStatement> GenerateSql(ChangeBase change, SqlGenerationContext context)
    {
        ArgumentNullException.ThrowIfNull(change);
        ArgumentNullException.ThrowIfNull(context);

        var statements = change switch
        {
            // Table changes (4)
            CreateTableChange c => GenerateCreateTable(c, context),
            DropTableChange c => GenerateDropTable(c, context),
            RenameTableChange c => GenerateRenameTable(c, context),
            SetTableRemarksChange c => GenerateSetTableRemarks(c, context),

            // Column changes (11)
            AddColumnChange c => GenerateAddColumn(c, context),
            DropColumnChange c => GenerateDropColumn(c, context),
            RenameColumnChange c => GenerateRenameColumn(c, context),
            ModifyDataTypeChange c => GenerateModifyDataType(c, context),
            AddAutoIncrementChange c => GenerateAddAutoIncrement(c, context),
            AddDefaultValueChange c => GenerateAddDefaultValue(c, context),
            DropDefaultValueChange c => GenerateDropDefaultValue(c, context),
            AddNotNullConstraintChange c => GenerateAddNotNullConstraint(c, context),
            DropNotNullConstraintChange c => GenerateDropNotNullConstraint(c, context),
            SetColumnRemarksChange c => GenerateSetColumnRemarks(c, context),
            MergeColumnsChange c => GenerateMergeColumns(c, context),

            // Constraint changes (9)
            AddPrimaryKeyChange c => GenerateAddPrimaryKey(c, context),
            DropPrimaryKeyChange c => GenerateDropPrimaryKey(c, context),
            AddForeignKeyConstraintChange c => GenerateAddForeignKeyConstraint(c, context),
            DropForeignKeyConstraintChange c => GenerateDropForeignKeyConstraint(c, context),
            DropAllForeignKeyConstraintsChange c => GenerateDropAllForeignKeyConstraints(c, context),
            AddUniqueConstraintChange c => GenerateAddUniqueConstraint(c, context),
            DropUniqueConstraintChange c => GenerateDropUniqueConstraint(c, context),
            AddCheckConstraintChange c => GenerateAddCheckConstraint(c, context),
            DropCheckConstraintChange c => GenerateDropCheckConstraint(c, context),

            // Index / View / Sequence changes (9)
            CreateIndexChange c => GenerateCreateIndex(c, context),
            DropIndexChange c => GenerateDropIndex(c, context),
            CreateViewChange c => GenerateCreateView(c, context),
            DropViewChange c => GenerateDropView(c, context),
            RenameViewChange c => GenerateRenameView(c, context),
            CreateSequenceChange c => GenerateCreateSequence(c, context),
            DropSequenceChange c => GenerateDropSequence(c, context),
            AlterSequenceChange c => GenerateAlterSequence(c, context),
            RenameSequenceChange c => GenerateRenameSequence(c, context),

            // Data & Misc changes (14) — LoadUpdateDataChange MUST precede LoadDataChange
            InsertChange c => GenerateInsert(c, context),
            UpdateChange c => GenerateUpdate(c, context),
            DeleteChange c => GenerateDelete(c, context),
            LoadUpdateDataChange c => GenerateLoadUpdateData(c, context),
            LoadDataChange c => GenerateLoadData(c, context),
            SqlChange c => GenerateRawSql(c),
            SqlFileChange c => GenerateSqlFile(c, context),
            EmptyChange => [],
            StopChange => [],
            OutputChange => [],
            TagDatabaseChange => [],
            ExecuteCommandChange => [],
            CustomChange c => GenerateCustomChange(c, context),
            AddLookupTableChange c => GenerateAddLookupTable(c, context),

            // Stored logic changes (10)
            CreateProcedureChange c => GenerateCreateProcedure(c, context),
            DropProcedureChange c => GenerateDropProcedure(c, context),
            CreateTriggerChange c => GenerateCreateTrigger(c, context),
            DropTriggerChange c => GenerateDropTrigger(c, context),
            CreateFunctionChange c => GenerateCreateFunction(c, context),
            DropFunctionChange c => GenerateDropFunction(c, context),
            CreatePackageChange c => GenerateCreatePackage(c, context),
            CreatePackageBodyChange c => GenerateCreatePackageBody(c, context),
            DropPackageChange c => GenerateDropPackage(c, context),
            DropPackageBodyChange c => GenerateDropPackageBody(c, context),

            _ => throw new NotSupportedException($"Unsupported change type '{change.GetType().Name}' ({change.ChangeName}) for dialect '{Name}'.")
        };

        if (context.ModifySqlRules is { Count: > 0 })
        {
            statements = ModifySqlApplier.Apply(
                statements,
                context.ModifySqlRules,
                Name,
                context.RuntimeContexts,
                context.RuntimeLabelFilter,
                context.IsRollback);
        }

        return statements;
    }

    public virtual IReadOnlyList<SqlStatement> GenerateCreateChangeLogTableSql(string tableName, string? schemaName)
    {
        var table = FormatTableName(null, schemaName, tableName);
        var tsType = MapDataType("TIMESTAMP");
        var sql =
            $"CREATE TABLE {table} (" +
            $"{QuoteIdentifier("ID")} {MapDataType("VARCHAR(255)")} NOT NULL, " +
            $"{QuoteIdentifier("AUTHOR")} {MapDataType("VARCHAR(255)")} NOT NULL, " +
            $"{QuoteIdentifier("FILENAME")} {MapDataType("VARCHAR(255)")} NOT NULL, " +
            $"{QuoteIdentifier("DATEEXECUTED")} {tsType} NOT NULL, " +
            $"{QuoteIdentifier("ORDEREXECUTED")} {MapDataType("INT")} NOT NULL, " +
            $"{QuoteIdentifier("EXECTYPE")} {MapDataType("VARCHAR(10)")} NOT NULL, " +
            $"{QuoteIdentifier("MD5SUM")} {MapDataType("VARCHAR(35)")}, " +
            $"{QuoteIdentifier("DESCRIPTION")} {MapDataType("VARCHAR(255)")}, " +
            $"{QuoteIdentifier("COMMENTS")} {MapDataType("VARCHAR(255)")}, " +
            $"{QuoteIdentifier("TAG")} {MapDataType("VARCHAR(255)")}, " +
            $"{QuoteIdentifier("LIQUIBASE")} {MapDataType("VARCHAR(20)")}, " +
            $"{QuoteIdentifier("CONTEXTS")} {MapDataType("VARCHAR(255)")}, " +
            $"{QuoteIdentifier("LABELS")} {MapDataType("VARCHAR(255)")}, " +
            $"{QuoteIdentifier("DEPLOYMENT_ID")} {MapDataType("VARCHAR(10)")}" +
            ")";
        return [new SqlStatement(sql)];
    }

    public virtual IReadOnlyList<SqlStatement> GenerateCreateChangeLogLockTableSql(string lockTableName, string? schemaName)
    {
        var table = FormatTableName(null, schemaName, lockTableName);
        var pkName = QuoteIdentifier($"PK_{lockTableName}");
        var sql =
            $"CREATE TABLE {table} (" +
            $"{QuoteIdentifier("ID")} {MapDataType("INT")} NOT NULL, " +
            $"{QuoteIdentifier("LOCKED")} {MapDataType("BOOLEAN")} NOT NULL, " +
            $"{QuoteIdentifier("LOCKGRANTED")} {MapDataType("TIMESTAMP")}, " +
            $"{QuoteIdentifier("LOCKEDBY")} {MapDataType("VARCHAR(255)")}, " +
            $"CONSTRAINT {pkName} PRIMARY KEY ({QuoteIdentifier("ID")})" +
            ")";
        return [new SqlStatement(sql)];
    }

    // -------------------------------------------------------------------------
    // Table Changes
    // -------------------------------------------------------------------------

    protected virtual IReadOnlyList<SqlStatement> GenerateCreateTable(CreateTableChange change, SqlGenerationContext context)
    {
        var q = context.QuotingStrategy;
        var table = FormatQualifiedObject(change.CatalogName, change.SchemaName, change.TableName, context);
        var sb = new StringBuilder();
        sb.Append("CREATE TABLE ");
        if (change.IfNotExists == true && SupportsCreateTableIfNotExists)
        {
            sb.Append("IF NOT EXISTS ");
        }

        sb.Append(table);
        sb.Append(" (");

        var definitions = new List<string>(change.Columns.Count + 4);
        var pkColumns = new List<string>();
        string? pkName = null;
        string? pkTablespace = null;
        var extraConstraints = new List<string>();
        var remarksStatements = new List<SqlStatement>();

        foreach (var col in change.Columns)
        {
            var isPk = col.Constraints?.PrimaryKey == true;
            if (isPk)
            {
                pkColumns.Add(QuoteIdentifier(col.Name, q));
                pkName ??= col.Constraints?.PrimaryKeyName;
                pkTablespace ??= col.Constraints?.PrimaryKeyTablespace;
            }

            definitions.Add(FormatColumnDefinition(col, context, inlinePrimaryKey: false, emitInlineConstraints: true, extraConstraints));

            if (!string.IsNullOrEmpty(col.Remarks) && SupportsCommentOn)
            {
                remarksStatements.AddRange(GenerateSetColumnRemarks(new SetColumnRemarksChange
                {
                    CatalogName = change.CatalogName,
                    SchemaName = change.SchemaName,
                    TableName = change.TableName,
                    ColumnName = col.Name,
                    ColumnDataType = col.Type,
                    Remarks = col.Remarks
                }, context));
            }
        }

        if (pkColumns.Count > 0)
        {
            var pkClause = !string.IsNullOrWhiteSpace(pkName)
                ? $"CONSTRAINT {QuoteIdentifier(pkName, q)} PRIMARY KEY ({string.Join(", ", pkColumns)})"
                : $"PRIMARY KEY ({string.Join(", ", pkColumns)})";
            if (!string.IsNullOrWhiteSpace(pkTablespace))
            {
                pkClause += FormatIndexTablespace(pkTablespace, q);
            }

            definitions.Add(pkClause);
        }

        definitions.AddRange(extraConstraints);

        sb.Append(string.Join(", ", definitions));
        sb.Append(')');

        if (!string.IsNullOrWhiteSpace(change.Tablespace))
        {
            sb.Append(FormatTableTablespace(change.Tablespace, q));
        }

        var result = new List<SqlStatement> { new(sb.ToString()) };

        if (!string.IsNullOrEmpty(change.Remarks) && SupportsCommentOn)
        {
            result.AddRange(GenerateSetTableRemarks(new SetTableRemarksChange
            {
                CatalogName = change.CatalogName,
                SchemaName = change.SchemaName,
                TableName = change.TableName,
                Remarks = change.Remarks
            }, context));
        }

        result.AddRange(remarksStatements);
        return result;
    }

    protected virtual string FormatTableTablespace(string tablespace, ObjectQuotingStrategy strategy) =>
        $" TABLESPACE {QuoteIdentifier(tablespace, strategy)}";

    protected virtual string FormatIndexTablespace(string tablespace, ObjectQuotingStrategy strategy) =>
        $" USING INDEX TABLESPACE {QuoteIdentifier(tablespace, strategy)}";

    protected virtual string FormatColumnDefinition(
        ColumnConfig col,
        SqlGenerationContext context,
        bool inlinePrimaryKey,
        bool emitInlineConstraints,
        List<string>? tableConstraints)
    {
        var q = context.QuotingStrategy;
        var sb = new StringBuilder();
        sb.Append(QuoteIdentifier(col.Name, q));

        if (!string.IsNullOrWhiteSpace(col.Type))
        {
            sb.Append(' ');
            sb.Append(MapDataType(col.Type));
        }

        if (SqlDialectHelpers.HasDefaultValue(col))
        {
            var defaultExpr = FormatDefaultValue(
                col.DefaultValue,
                col.DefaultValueNumeric,
                col.DefaultValueBoolean,
                col.DefaultValueDate,
                col.DefaultValueComputed,
                col.DefaultValueSequenceNext,
                context);
            if (!string.IsNullOrWhiteSpace(col.DefaultValueConstraintName))
            {
                sb.Append($" CONSTRAINT {QuoteIdentifier(col.DefaultValueConstraintName, q)}");
            }

            sb.Append($" DEFAULT {defaultExpr}");
        }

        if (col.AutoIncrement == true)
        {
            AppendAutoIncrementClause(sb, col);
        }

        if (col.Constraints is { } c)
        {
            if (inlinePrimaryKey && c.PrimaryKey == true)
            {
                sb.Append(" PRIMARY KEY");
            }

            if (c.Nullable == false)
            {
                if (!string.IsNullOrWhiteSpace(c.NotNullConstraintName))
                {
                    sb.Append($" CONSTRAINT {QuoteIdentifier(c.NotNullConstraintName, q)}");
                }

                sb.Append(" NOT NULL");
            }

            if (emitInlineConstraints)
            {
                if (c.Unique == true)
                {
                    var uqClause = !string.IsNullOrWhiteSpace(c.UniqueConstraintName)
                        ? $"CONSTRAINT {QuoteIdentifier(c.UniqueConstraintName, q)} UNIQUE ({QuoteIdentifier(col.Name, q)})"
                        : $"UNIQUE ({QuoteIdentifier(col.Name, q)})";
                    if (tableConstraints is not null)
                    {
                        tableConstraints.Add(uqClause);
                    }
                    else
                    {
                        sb.Append(" UNIQUE");
                    }
                }

                if (!string.IsNullOrWhiteSpace(c.CheckConstraint))
                {
                    sb.Append($" CHECK ({c.CheckConstraint})");
                }

                var (fkSchema, fkTable, fkCol) = ResolveForeignKeyTarget(c);
                if (!string.IsNullOrWhiteSpace(fkTable) && !string.IsNullOrWhiteSpace(fkCol))
                {
                    var refTable = FormatQualifiedObject(c.ReferencedTableCatalogName, fkSchema, fkTable, context);
                    var refCols = string.Join(", ", SqlDialectHelpers.SplitColumnList(fkCol).Select(x => QuoteIdentifier(x, q)));
                    var fkSb = new StringBuilder();
                    if (!string.IsNullOrWhiteSpace(c.ForeignKeyName))
                    {
                        fkSb.Append($"CONSTRAINT {QuoteIdentifier(c.ForeignKeyName, q)} ");
                    }

                    if (tableConstraints is not null)
                    {
                        fkSb.Append($"FOREIGN KEY ({QuoteIdentifier(col.Name, q)}) REFERENCES {refTable}({refCols})");
                    }
                    else
                    {
                        fkSb.Append($"REFERENCES {refTable}({refCols})");
                    }

                    if (c.DeleteCascade == true)
                    {
                        fkSb.Append(" ON DELETE CASCADE");
                    }

                    if (SupportsDeferrableConstraints && c.Deferrable == true)
                    {
                        fkSb.Append(" DEFERRABLE");
                        if (c.InitiallyDeferred == true)
                        {
                            fkSb.Append(" INITIALLY DEFERRED");
                        }
                    }

                    if (tableConstraints is not null)
                    {
                        tableConstraints.Add(fkSb.ToString());
                    }
                    else
                    {
                        sb.Append(' ');
                        sb.Append(fkSb);
                    }
                }
            }
        }

        return sb.ToString();
    }

    protected static (string? Schema, string? Table, string? Columns) ResolveForeignKeyTarget(ConstraintsConfig c)
    {
        if (!string.IsNullOrWhiteSpace(c.ReferencedTableName))
        {
            return (c.ReferencedTableSchemaName, c.ReferencedTableName, c.ReferencedColumnNames);
        }

        if (!string.IsNullOrWhiteSpace(c.References))
        {
            return SqlDialectHelpers.ParseReferences(c.References);
        }

        return (null, null, null);
    }

    protected virtual void AppendAutoIncrementClause(StringBuilder sb, ColumnConfig col)
    {
        sb.Append(" GENERATED BY DEFAULT AS IDENTITY");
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

    protected virtual IReadOnlyList<SqlStatement> GenerateDropTable(DropTableChange change, SqlGenerationContext context)
    {
        var table = FormatQualifiedObject(change.CatalogName, change.SchemaName, change.TableName, context);
        var ifExists = SupportsDropTableIfExists ? "IF EXISTS " : string.Empty;
        var cascade = change.CascadeConstraints == true ? " CASCADE" : string.Empty;
        return [new SqlStatement($"DROP TABLE {ifExists}{table}{cascade}")];
    }

    protected virtual IReadOnlyList<SqlStatement> GenerateRenameTable(RenameTableChange change, SqlGenerationContext context)
    {
        var q = context.QuotingStrategy;
        var oldTable = FormatQualifiedObject(change.CatalogName, change.SchemaName, change.OldTableName, context);
        var newTable = QuoteIdentifier(change.NewTableName, q);
        return [new SqlStatement($"ALTER TABLE {oldTable} RENAME TO {newTable}")];
    }

    protected virtual IReadOnlyList<SqlStatement> GenerateSetTableRemarks(SetTableRemarksChange change, SqlGenerationContext context)
    {
        var table = FormatQualifiedObject(change.CatalogName, change.SchemaName, change.TableName, context);
        var remarks = SqlDialectHelpers.QuoteStringLiteral(change.Remarks ?? string.Empty);
        return [new SqlStatement($"COMMENT ON TABLE {table} IS {remarks}")];
    }

    // -------------------------------------------------------------------------
    // Column Changes
    // -------------------------------------------------------------------------

    protected virtual IReadOnlyList<SqlStatement> GenerateAddColumn(AddColumnChange change, SqlGenerationContext context)
    {
        var table = FormatQualifiedObject(change.CatalogName, change.SchemaName, change.TableName, context);
        var statements = new List<SqlStatement>();

        foreach (var col in change.Columns)
        {
            var tableConstraints = new List<string>();
            var colDef = FormatColumnDefinition(col, context, inlinePrimaryKey: false, emitInlineConstraints: true, tableConstraints);
            statements.Add(new SqlStatement($"ALTER TABLE {table} ADD COLUMN {colDef}"));

            foreach (var constraint in tableConstraints)
            {
                statements.Add(new SqlStatement($"ALTER TABLE {table} ADD {constraint}"));
            }

            if (!string.IsNullOrEmpty(col.Remarks) && SupportsCommentOn)
            {
                statements.AddRange(GenerateSetColumnRemarks(new SetColumnRemarksChange
                {
                    CatalogName = change.CatalogName,
                    SchemaName = change.SchemaName,
                    TableName = change.TableName,
                    ColumnName = col.Name,
                    ColumnDataType = col.Type,
                    Remarks = col.Remarks
                }, context));
            }
        }

        return statements;
    }

    protected virtual IReadOnlyList<SqlStatement> GenerateDropColumn(DropColumnChange change, SqlGenerationContext context)
    {
        var q = context.QuotingStrategy;
        var table = FormatQualifiedObject(change.CatalogName, change.SchemaName, change.TableName, context);
        var names = new List<string>();
        if (!string.IsNullOrWhiteSpace(change.ColumnName))
        {
            names.Add(change.ColumnName);
        }

        foreach (var col in change.Columns)
        {
            if (!string.IsNullOrWhiteSpace(col.Name))
            {
                names.Add(col.Name);
            }
        }

        var statements = new List<SqlStatement>(names.Count);
        foreach (var name in names)
        {
            statements.Add(new SqlStatement($"ALTER TABLE {table} DROP COLUMN {QuoteIdentifier(name, q)}"));
        }

        return statements;
    }

    protected virtual IReadOnlyList<SqlStatement> GenerateRenameColumn(RenameColumnChange change, SqlGenerationContext context)
    {
        var q = context.QuotingStrategy;
        var table = FormatQualifiedObject(change.CatalogName, change.SchemaName, change.TableName, context);
        return [new SqlStatement($"ALTER TABLE {table} RENAME COLUMN {QuoteIdentifier(change.OldColumnName, q)} TO {QuoteIdentifier(change.NewColumnName, q)}")];
    }

    protected virtual IReadOnlyList<SqlStatement> GenerateModifyDataType(ModifyDataTypeChange change, SqlGenerationContext context)
    {
        var q = context.QuotingStrategy;
        var table = FormatQualifiedObject(change.CatalogName, change.SchemaName, change.TableName, context);
        return [new SqlStatement($"ALTER TABLE {table} ALTER COLUMN {QuoteIdentifier(change.ColumnName, q)} SET DATA TYPE {MapDataType(change.NewDataType)}")];
    }

    protected virtual IReadOnlyList<SqlStatement> GenerateAddAutoIncrement(AddAutoIncrementChange change, SqlGenerationContext context)
    {
        var q = context.QuotingStrategy;
        var table = FormatQualifiedObject(change.CatalogName, change.SchemaName, change.TableName, context);
        var col = QuoteIdentifier(change.ColumnName, q);
        var sb = new StringBuilder();
        sb.Append($"ALTER TABLE {table} ALTER COLUMN {col} ADD GENERATED BY DEFAULT AS IDENTITY");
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

    protected virtual IReadOnlyList<SqlStatement> GenerateAddDefaultValue(AddDefaultValueChange change, SqlGenerationContext context)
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
        return [new SqlStatement($"ALTER TABLE {table} ALTER COLUMN {QuoteIdentifier(change.ColumnName, q)} SET DEFAULT {expr}")];
    }

    protected virtual IReadOnlyList<SqlStatement> GenerateDropDefaultValue(DropDefaultValueChange change, SqlGenerationContext context)
    {
        var q = context.QuotingStrategy;
        var table = FormatQualifiedObject(change.CatalogName, change.SchemaName, change.TableName, context);
        return [new SqlStatement($"ALTER TABLE {table} ALTER COLUMN {QuoteIdentifier(change.ColumnName, q)} DROP DEFAULT")];
    }

    protected virtual IReadOnlyList<SqlStatement> GenerateAddNotNullConstraint(AddNotNullConstraintChange change, SqlGenerationContext context)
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

        statements.Add(new SqlStatement($"ALTER TABLE {table} ALTER COLUMN {col} SET NOT NULL"));
        return statements;
    }

    protected string FormatTypedLiteral(string value, string? dataType)
    {
        if (string.IsNullOrWhiteSpace(dataType))
        {
            return SqlDialectHelpers.QuoteStringLiteral(value);
        }

        var (baseType, _, _, _) = SqlDialectHelpers.ParseDataType(dataType);
        return baseType switch
        {
            "INT" or "INTEGER" or "BIGINT" or "SMALLINT" or "TINYINT" or "DECIMAL" or "NUMERIC" or "NUMBER" or "FLOAT" or "DOUBLE" or "DOUBLE PRECISION" or "REAL"
                => value.Trim(),
            "BOOLEAN" or "BOOL" or "BIT"
                => FormatBooleanLiteral(ParseBoolean(value)),
            "DATE" or "TIME" or "DATETIME" or "DATETIME2" or "TIMESTAMP" or "TIMESTAMPTZ"
                => FormatDateLiteral(value),
            _ => SqlDialectHelpers.QuoteStringLiteral(value)
        };
    }

    protected virtual IReadOnlyList<SqlStatement> GenerateDropNotNullConstraint(DropNotNullConstraintChange change, SqlGenerationContext context)
    {
        var q = context.QuotingStrategy;
        var table = FormatQualifiedObject(change.CatalogName, change.SchemaName, change.TableName, context);
        return [new SqlStatement($"ALTER TABLE {table} ALTER COLUMN {QuoteIdentifier(change.ColumnName, q)} DROP NOT NULL")];
    }

    protected virtual IReadOnlyList<SqlStatement> GenerateSetColumnRemarks(SetColumnRemarksChange change, SqlGenerationContext context)
    {
        var q = context.QuotingStrategy;
        var table = FormatQualifiedObject(change.CatalogName, change.SchemaName, change.TableName, context);
        var remarks = SqlDialectHelpers.QuoteStringLiteral(change.Remarks ?? string.Empty);
        return [new SqlStatement($"COMMENT ON COLUMN {table}.{QuoteIdentifier(change.ColumnName, q)} IS {remarks}")];
    }

    protected virtual string FormatConcatExpression(string col1, string joinString, string col2) =>
        $"{col1} || {SqlDialectHelpers.QuoteStringLiteral(joinString)} || {col2}";

    protected virtual IReadOnlyList<SqlStatement> GenerateMergeColumns(MergeColumnsChange change, SqlGenerationContext context)
    {
        var q = context.QuotingStrategy;
        var table = FormatQualifiedObject(change.CatalogName, change.SchemaName, change.TableName, context);
        var col1 = QuoteIdentifier(change.Column1Name, q);
        var col2 = QuoteIdentifier(change.Column2Name, q);
        var finalCol = QuoteIdentifier(change.FinalColumnName, q);
        var concat = FormatConcatExpression(col1, change.JoinString ?? string.Empty, col2);

        var result = new List<SqlStatement>();
        result.AddRange(GenerateAddColumn(new AddColumnChange
        {
            CatalogName = change.CatalogName,
            SchemaName = change.SchemaName,
            TableName = change.TableName,
            Columns = [new ColumnConfig { Name = change.FinalColumnName, Type = change.FinalColumnType }]
        }, context));

        result.Add(new SqlStatement($"UPDATE {table} SET {finalCol} = {concat}"));

        result.AddRange(GenerateDropColumn(new DropColumnChange
        {
            CatalogName = change.CatalogName,
            SchemaName = change.SchemaName,
            TableName = change.TableName,
            ColumnName = change.Column1Name
        }, context));

        result.AddRange(GenerateDropColumn(new DropColumnChange
        {
            CatalogName = change.CatalogName,
            SchemaName = change.SchemaName,
            TableName = change.TableName,
            ColumnName = change.Column2Name
        }, context));

        return result;
    }

    // -------------------------------------------------------------------------
    // Constraint Changes
    // -------------------------------------------------------------------------

    protected virtual IReadOnlyList<SqlStatement> GenerateAddPrimaryKey(AddPrimaryKeyChange change, SqlGenerationContext context)
    {
        var q = context.QuotingStrategy;
        var table = FormatQualifiedObject(change.CatalogName, change.SchemaName, change.TableName, context);
        var cols = string.Join(", ", SqlDialectHelpers.SplitColumnList(change.ColumnNames).Select(c => QuoteIdentifier(c, q)));
        var constraintClause = !string.IsNullOrWhiteSpace(change.ConstraintName)
            ? $"CONSTRAINT {QuoteIdentifier(change.ConstraintName, q)} "
            : string.Empty;
        var sql = $"ALTER TABLE {table} ADD {constraintClause}PRIMARY KEY ({cols})";
        if (!string.IsNullOrWhiteSpace(change.Tablespace))
        {
            sql += FormatIndexTablespace(change.Tablespace, q);
        }

        return [new SqlStatement(sql)];
    }

    protected virtual IReadOnlyList<SqlStatement> GenerateDropPrimaryKey(DropPrimaryKeyChange change, SqlGenerationContext context)
    {
        var q = context.QuotingStrategy;
        var table = FormatQualifiedObject(change.CatalogName, change.SchemaName, change.TableName, context);
        var name = string.IsNullOrWhiteSpace(change.ConstraintName)
            ? $"PK_{change.TableName}"
            : change.ConstraintName;
        return [new SqlStatement($"ALTER TABLE {table} DROP CONSTRAINT {QuoteIdentifier(name, q)}")];
    }

    protected virtual IReadOnlyList<SqlStatement> GenerateAddForeignKeyConstraint(AddForeignKeyConstraintChange change, SqlGenerationContext context)
    {
        var q = context.QuotingStrategy;
        var baseTable = FormatQualifiedObject(change.BaseTableCatalogName, change.BaseTableSchemaName, change.BaseTableName, context);
        var refTable = FormatQualifiedObject(change.ReferencedTableCatalogName, change.ReferencedTableSchemaName, change.ReferencedTableName, context);
        var baseCols = string.Join(", ", SqlDialectHelpers.SplitColumnList(change.BaseColumnNames).Select(c => QuoteIdentifier(c, q)));
        var refCols = string.Join(", ", SqlDialectHelpers.SplitColumnList(change.ReferencedColumnNames).Select(c => QuoteIdentifier(c, q)));

        var sb = new StringBuilder();
        sb.Append($"ALTER TABLE {baseTable} ADD CONSTRAINT {QuoteIdentifier(change.ConstraintName, q)} ");
        sb.Append($"FOREIGN KEY ({baseCols}) REFERENCES {refTable} ({refCols})");

        if (!string.IsNullOrWhiteSpace(change.OnDelete))
        {
            sb.Append($" ON DELETE {change.OnDelete.Trim().ToUpperInvariant()}");
        }

        if (!string.IsNullOrWhiteSpace(change.OnUpdate))
        {
            sb.Append($" ON UPDATE {change.OnUpdate.Trim().ToUpperInvariant()}");
        }

        if (SupportsDeferrableConstraints && change.Deferrable == true)
        {
            sb.Append(" DEFERRABLE");
            if (change.InitiallyDeferred == true)
            {
                sb.Append(" INITIALLY DEFERRED");
            }
        }

        return [new SqlStatement(sb.ToString())];
    }

    protected virtual IReadOnlyList<SqlStatement> GenerateDropForeignKeyConstraint(DropForeignKeyConstraintChange change, SqlGenerationContext context)
    {
        var q = context.QuotingStrategy;
        var baseTable = FormatQualifiedObject(change.BaseTableCatalogName, change.BaseTableSchemaName, change.BaseTableName, context);
        return [new SqlStatement($"ALTER TABLE {baseTable} DROP CONSTRAINT {QuoteIdentifier(change.ConstraintName, q)}")];
    }

    protected virtual IReadOnlyList<SqlStatement> GenerateDropAllForeignKeyConstraints(DropAllForeignKeyConstraintsChange change, SqlGenerationContext context)
    {
        throw new NotSupportedException(
            $"dropAllForeignKeyConstraints on table '{change.BaseTableName}' requires live metadata inspection and cannot be generated statically for dialect '{Name}'.");
    }

    protected virtual IReadOnlyList<SqlStatement> GenerateAddUniqueConstraint(AddUniqueConstraintChange change, SqlGenerationContext context)
    {
        var q = context.QuotingStrategy;
        var table = FormatQualifiedObject(change.CatalogName, change.SchemaName, change.TableName, context);
        var cols = string.Join(", ", SqlDialectHelpers.SplitColumnList(change.ColumnNames).Select(c => QuoteIdentifier(c, q)));
        var constraintClause = !string.IsNullOrWhiteSpace(change.ConstraintName)
            ? $"CONSTRAINT {QuoteIdentifier(change.ConstraintName, q)} "
            : string.Empty;
        var sb = new StringBuilder();
        sb.Append($"ALTER TABLE {table} ADD {constraintClause}UNIQUE ({cols})");

        if (SupportsDeferrableConstraints && change.Deferrable == true)
        {
            sb.Append(" DEFERRABLE");
            if (change.InitiallyDeferred == true)
            {
                sb.Append(" INITIALLY DEFERRED");
            }
        }

        return [new SqlStatement(sb.ToString())];
    }

    protected virtual IReadOnlyList<SqlStatement> GenerateDropUniqueConstraint(DropUniqueConstraintChange change, SqlGenerationContext context)
    {
        var q = context.QuotingStrategy;
        var table = FormatQualifiedObject(change.CatalogName, change.SchemaName, change.TableName, context);
        return [new SqlStatement($"ALTER TABLE {table} DROP CONSTRAINT {QuoteIdentifier(change.ConstraintName, q)}")];
    }

    protected virtual IReadOnlyList<SqlStatement> GenerateAddCheckConstraint(AddCheckConstraintChange change, SqlGenerationContext context)
    {
        var q = context.QuotingStrategy;
        var table = FormatQualifiedObject(change.CatalogName, change.SchemaName, change.TableName, context);
        return [new SqlStatement($"ALTER TABLE {table} ADD CONSTRAINT {QuoteIdentifier(change.ConstraintName, q)} CHECK ({change.ConstraintBody})")];
    }

    protected virtual IReadOnlyList<SqlStatement> GenerateDropCheckConstraint(DropCheckConstraintChange change, SqlGenerationContext context)
    {
        var q = context.QuotingStrategy;
        var table = FormatQualifiedObject(change.CatalogName, change.SchemaName, change.TableName, context);
        return [new SqlStatement($"ALTER TABLE {table} DROP CONSTRAINT {QuoteIdentifier(change.ConstraintName, q)}")];
    }

    // -------------------------------------------------------------------------
    // Index / View / Sequence Changes
    // -------------------------------------------------------------------------

    protected virtual IReadOnlyList<SqlStatement> GenerateCreateIndex(CreateIndexChange change, SqlGenerationContext context)
    {
        var q = context.QuotingStrategy;
        var table = FormatQualifiedObject(change.CatalogName, change.SchemaName, change.TableName, context);
        var idxName = QuoteIdentifier(change.IndexName, q);
        var unique = change.Unique == true ? "UNIQUE " : string.Empty;
        var cols = change.Columns.Select(c =>
        {
            var expr = c.Computed == true ? c.Name : QuoteIdentifier(c.Name, q);
            return c.Descending == true ? $"{expr} DESC" : expr;
        });

        var sql = $"CREATE {unique}INDEX {idxName} ON {table}({string.Join(", ", cols)})";
        if (!string.IsNullOrWhiteSpace(change.Tablespace))
        {
            sql += FormatTableTablespace(change.Tablespace, q);
        }

        return [new SqlStatement(sql)];
    }

    protected virtual IReadOnlyList<SqlStatement> GenerateDropIndex(DropIndexChange change, SqlGenerationContext context)
    {
        var q = context.QuotingStrategy;
        if (SupportsDropIndexOnTable && !string.IsNullOrWhiteSpace(change.TableName))
        {
            var table = FormatQualifiedObject(change.CatalogName, change.SchemaName, change.TableName, context);
            return [new SqlStatement($"DROP INDEX {QuoteIdentifier(change.IndexName, q)} ON {table}")];
        }

        var idx = FormatQualifiedObject(change.CatalogName, change.SchemaName, change.IndexName, context);
        return [new SqlStatement($"DROP INDEX {idx}")];
    }

    protected virtual IReadOnlyList<SqlStatement> GenerateCreateView(CreateViewChange change, SqlGenerationContext context)
    {
        var view = FormatQualifiedObject(change.CatalogName, change.SchemaName, change.ViewName, context);
        var query = ResolveViewQuery(change, context);
        if (change.FullDefinition == true)
        {
            return [new SqlStatement(query.Trim())];
        }

        var createKw = change.ReplaceIfExists == true && SupportsCreateOrReplaceView
            ? "CREATE OR REPLACE VIEW"
            : "CREATE VIEW";
        var result = new List<SqlStatement> { new($"{createKw} {view} AS {query.Trim().TrimEnd(';')}") };

        if (!string.IsNullOrEmpty(change.Remarks) && SupportsCommentOn)
        {
            var remarks = SqlDialectHelpers.QuoteStringLiteral(change.Remarks);
            result.Add(new SqlStatement($"COMMENT ON VIEW {view} IS {remarks}"));
        }

        return result;
    }

    protected static string ResolveViewQuery(CreateViewChange change, SqlGenerationContext context)
    {
        if (!string.IsNullOrWhiteSpace(change.SelectQuery))
        {
            return change.SelectQuery;
        }

        if (!string.IsNullOrWhiteSpace(change.Path) && context.ResourceAccessor is not null)
        {
            var resolved = change.RelativeToChangelogFile == true && !string.IsNullOrEmpty(context.ChangeLogPhysicalFilePath)
                ? context.ResourceAccessor.ResolveRelativePath(context.ChangeLogPhysicalFilePath, change.Path)
                : change.Path;
            var target = context.ResourceAccessor.Exists(resolved) ? resolved : change.Path;
            var encoding = string.IsNullOrWhiteSpace(change.Encoding) ? Encoding.UTF8 : Encoding.GetEncoding(change.Encoding);
            return context.ResourceAccessor.ReadAllText(target, encoding);
        }

        throw new ValidationFailedException($"createView '{change.ViewName}' must specify selectQuery or path.");
    }

    protected virtual IReadOnlyList<SqlStatement> GenerateDropView(DropViewChange change, SqlGenerationContext context)
    {
        var view = FormatQualifiedObject(change.CatalogName, change.SchemaName, change.ViewName, context);
        var ifExists = change.IfExists == true && SupportsDropViewIfExists ? "IF EXISTS " : string.Empty;
        return [new SqlStatement($"DROP VIEW {ifExists}{view}")];
    }

    protected virtual IReadOnlyList<SqlStatement> GenerateRenameView(RenameViewChange change, SqlGenerationContext context)
    {
        var q = context.QuotingStrategy;
        var oldView = FormatQualifiedObject(change.CatalogName, change.SchemaName, change.OldViewName, context);
        return [new SqlStatement($"ALTER VIEW {oldView} RENAME TO {QuoteIdentifier(change.NewViewName, q)}")];
    }

    protected virtual IReadOnlyList<SqlStatement> GenerateCreateSequence(CreateSequenceChange change, SqlGenerationContext context)
    {
        if (!SupportsSequences)
        {
            throw new NotSupportedException($"Sequences are not supported by dialect '{Name}'.");
        }

        var seq = FormatQualifiedObject(change.CatalogName, change.SchemaName, change.SequenceName, context);
        var sb = new StringBuilder();
        sb.Append($"CREATE SEQUENCE {seq}");

        if (SupportsSequenceDataType && !string.IsNullOrWhiteSpace(change.DataType))
        {
            sb.Append($" AS {MapDataType(change.DataType)}");
        }

        if (change.StartValue.HasValue)
        {
            sb.Append($" START WITH {change.StartValue.Value}");
        }

        if (change.IncrementBy.HasValue)
        {
            sb.Append($" INCREMENT BY {change.IncrementBy.Value}");
        }

        if (change.MinValue.HasValue)
        {
            sb.Append($" MINVALUE {change.MinValue.Value}");
        }

        if (change.MaxValue.HasValue)
        {
            sb.Append($" MAXVALUE {change.MaxValue.Value}");
        }

        if (change.CacheSize.HasValue)
        {
            sb.Append(change.CacheSize.Value <= 0 ? " NO CACHE" : $" CACHE {change.CacheSize.Value}");
        }

        if (change.Cycle.HasValue)
        {
            sb.Append(change.Cycle.Value ? " CYCLE" : " NO CYCLE");
        }

        return [new SqlStatement(sb.ToString())];
    }

    protected virtual IReadOnlyList<SqlStatement> GenerateDropSequence(DropSequenceChange change, SqlGenerationContext context)
    {
        if (!SupportsSequences)
        {
            throw new NotSupportedException($"Sequences are not supported by dialect '{Name}'.");
        }

        var seq = FormatQualifiedObject(change.CatalogName, change.SchemaName, change.SequenceName, context);
        return [new SqlStatement($"DROP SEQUENCE {seq}")];
    }

    protected virtual IReadOnlyList<SqlStatement> GenerateAlterSequence(AlterSequenceChange change, SqlGenerationContext context)
    {
        if (!SupportsSequences)
        {
            throw new NotSupportedException($"Sequences are not supported by dialect '{Name}'.");
        }

        var seq = FormatQualifiedObject(change.CatalogName, change.SchemaName, change.SequenceName, context);
        var sb = new StringBuilder();
        sb.Append($"ALTER SEQUENCE {seq}");

        if (change.RestartWith.HasValue)
        {
            sb.Append($" RESTART WITH {change.RestartWith.Value}");
        }

        if (change.IncrementBy.HasValue)
        {
            sb.Append($" INCREMENT BY {change.IncrementBy.Value}");
        }

        if (change.MinValue.HasValue)
        {
            sb.Append($" MINVALUE {change.MinValue.Value}");
        }

        if (change.MaxValue.HasValue)
        {
            sb.Append($" MAXVALUE {change.MaxValue.Value}");
        }

        if (change.CacheSize.HasValue)
        {
            sb.Append(change.CacheSize.Value <= 0 ? " NO CACHE" : $" CACHE {change.CacheSize.Value}");
        }

        if (change.Cycle.HasValue)
        {
            sb.Append(change.Cycle.Value ? " CYCLE" : " NO CYCLE");
        }

        return [new SqlStatement(sb.ToString())];
    }

    protected virtual IReadOnlyList<SqlStatement> GenerateRenameSequence(RenameSequenceChange change, SqlGenerationContext context)
    {
        if (!SupportsSequences)
        {
            throw new NotSupportedException($"Sequences are not supported by dialect '{Name}'.");
        }

        var q = context.QuotingStrategy;
        var oldSeq = FormatQualifiedObject(change.CatalogName, change.SchemaName, change.OldSequenceName, context);
        return [new SqlStatement($"ALTER SEQUENCE {oldSeq} RENAME TO {QuoteIdentifier(change.NewSequenceName, q)}")];
    }

    // -------------------------------------------------------------------------
    // Data & Misc Changes
    // -------------------------------------------------------------------------

    protected virtual IReadOnlyList<SqlStatement> GenerateInsert(InsertChange change, SqlGenerationContext context)
    {
        var q = context.QuotingStrategy;
        var table = FormatQualifiedObject(change.CatalogName, change.SchemaName, change.TableName, context);
        var cols = change.Columns.Select(c => QuoteIdentifier(c.Name, q)).ToList();
        var vals = change.Columns.Select(c => FormatColumnValue(c, context)).ToList();
        return [new SqlStatement($"INSERT INTO {table} ({string.Join(", ", cols)}) VALUES ({string.Join(", ", vals)})")];
    }

    protected virtual IReadOnlyList<SqlStatement> GenerateUpdate(UpdateChange change, SqlGenerationContext context)
    {
        var q = context.QuotingStrategy;
        var table = FormatQualifiedObject(change.CatalogName, change.SchemaName, change.TableName, context);
        var sets = change.Columns.Select(c => $"{QuoteIdentifier(c.Name, q)} = {FormatColumnValue(c, context)}");
        var sb = new StringBuilder();
        sb.Append($"UPDATE {table} SET {string.Join(", ", sets)}");

        var where = FormatWhereClause(change.Where, change.WhereParams, context);
        if (!string.IsNullOrWhiteSpace(where))
        {
            sb.Append($" WHERE {where}");
        }

        return [new SqlStatement(sb.ToString())];
    }

    protected virtual IReadOnlyList<SqlStatement> GenerateDelete(DeleteChange change, SqlGenerationContext context)
    {
        var table = FormatQualifiedObject(change.CatalogName, change.SchemaName, change.TableName, context);
        var sb = new StringBuilder();
        sb.Append($"DELETE FROM {table}");

        var where = FormatWhereClause(change.Where, change.WhereParams, context);
        if (!string.IsNullOrWhiteSpace(where))
        {
            sb.Append($" WHERE {where}");
        }

        return [new SqlStatement(sb.ToString())];
    }

    protected string? FormatWhereClause(string? where, IReadOnlyList<ColumnConfig> whereParams, SqlGenerationContext context)
    {
        if (string.IsNullOrWhiteSpace(where))
        {
            return null;
        }

        var result = where.Trim();
        foreach (var param in whereParams)
        {
            var value = FormatColumnValue(param, context);
            var namedToken = $":name";
            if (!string.IsNullOrEmpty(param.Name))
            {
                var explicitNamed = $":{param.Name}";
                if (result.Contains(explicitNamed, StringComparison.OrdinalIgnoreCase))
                {
                    result = ReplaceFirstIgnoreCase(result, explicitNamed, value);
                    continue;
                }
            }

            if (result.Contains(namedToken, StringComparison.OrdinalIgnoreCase))
            {
                result = ReplaceFirstIgnoreCase(result, namedToken, value);
            }
            else if (result.Contains('?', StringComparison.Ordinal))
            {
                result = ReplaceFirst(result, "?", value);
            }
        }

        return result;
    }

    private static string ReplaceFirst(string input, string search, string replacement)
    {
        var idx = input.IndexOf(search, StringComparison.Ordinal);
        return idx < 0 ? input : string.Concat(input.AsSpan(0, idx), replacement, input.AsSpan(idx + search.Length));
    }

    private static string ReplaceFirstIgnoreCase(string input, string search, string replacement)
    {
        var idx = input.IndexOf(search, StringComparison.OrdinalIgnoreCase);
        return idx < 0 ? input : string.Concat(input.AsSpan(0, idx), replacement, input.AsSpan(idx + search.Length));
    }

    protected virtual IReadOnlyList<SqlStatement> GenerateLoadData(LoadDataChange change, SqlGenerationContext context)
    {
        if (context.ResourceAccessor is null || context.CsvReader is null)
        {
            return [];
        }

        var csv = ReadCsv(change, context);
        if (csv.Rows.Count == 0)
        {
            return [];
        }

        var q = context.QuotingStrategy;
        var table = FormatQualifiedObject(change.CatalogName, change.SchemaName, change.TableName, context);
        var mappings = ResolveLoadDataColumns(csv.Headers, change.Columns);
        var statements = new List<SqlStatement>(csv.Rows.Count);

        foreach (var row in csv.Rows)
        {
            var colNames = new List<string>(mappings.Count);
            var colValues = new List<string>(mappings.Count);

            foreach (var mapping in mappings)
            {
                if (mapping.Type == LoadDataColumnType.Skip)
                {
                    continue;
                }

                var raw = mapping.SourceIndex >= 0 && mapping.SourceIndex < row.Count ? row[mapping.SourceIndex] : null;
                var valueSql = FormatLoadDataValue(raw, mapping, context);
                colNames.Add(QuoteIdentifier(mapping.TargetName, q));
                colValues.Add(valueSql);
            }

            if (colNames.Count > 0)
            {
                statements.Add(new SqlStatement(
                    $"INSERT INTO {table} ({string.Join(", ", colNames)}) VALUES ({string.Join(", ", colValues)})"));
            }
        }

        return statements;
    }

    protected virtual IReadOnlyList<SqlStatement> GenerateLoadUpdateData(LoadUpdateDataChange change, SqlGenerationContext context)
    {
        if (context.ResourceAccessor is null || context.CsvReader is null)
        {
            return [];
        }

        var csv = ReadCsv(change, context);
        if (csv.Rows.Count == 0)
        {
            return [];
        }

        var q = context.QuotingStrategy;
        var table = FormatQualifiedObject(change.CatalogName, change.SchemaName, change.TableName, context);
        var mappings = ResolveLoadDataColumns(csv.Headers, change.Columns);
        var pkNames = new HashSet<string>(SqlDialectHelpers.SplitColumnList(change.PrimaryKey), StringComparer.OrdinalIgnoreCase);
        var statements = new List<SqlStatement>(csv.Rows.Count);

        foreach (var row in csv.Rows)
        {
            var allCols = new List<(string Name, string Quoted, string ValueSql, bool IsPk, bool AllowUpdate)>();

            foreach (var mapping in mappings)
            {
                if (mapping.Type == LoadDataColumnType.Skip)
                {
                    continue;
                }

                var raw = mapping.SourceIndex >= 0 && mapping.SourceIndex < row.Count ? row[mapping.SourceIndex] : null;
                var valueSql = FormatLoadDataValue(raw, mapping, context);
                allCols.Add((mapping.TargetName, QuoteIdentifier(mapping.TargetName, q), valueSql, pkNames.Contains(mapping.TargetName), mapping.AllowUpdate));
            }

            if (allCols.Count == 0)
            {
                continue;
            }

            var pkCols = allCols.Where(c => c.IsPk).ToList();
            var updateCols = allCols.Where(c => !c.IsPk && c.AllowUpdate).ToList();

            if (change.OnlyUpdate && pkCols.Count > 0 && updateCols.Count > 0)
            {
                var setClause = string.Join(", ", updateCols.Select(c => $"{c.Quoted} = {c.ValueSql}"));
                var whereClause = string.Join(" AND ", pkCols.Select(c => $"{c.Quoted} = {c.ValueSql}"));
                statements.Add(new SqlStatement($"UPDATE {table} SET {setClause} WHERE {whereClause}"));
            }
            else if (pkCols.Count > 0)
            {
                var colList = string.Join(", ", allCols.Select(c => c.Quoted));
                var valList = string.Join(", ", allCols.Select(c => c.ValueSql));
                var upsertSql = FormatUpsertStatement(table, colList, valList, pkCols, updateCols);
                statements.Add(new SqlStatement(upsertSql));
            }
            else
            {
                var colList = string.Join(", ", allCols.Select(c => c.Quoted));
                var valList = string.Join(", ", allCols.Select(c => c.ValueSql));
                statements.Add(new SqlStatement($"INSERT INTO {table} ({colList}) VALUES ({valList})"));
            }
        }

        return statements;
    }

    protected virtual string FormatUpsertStatement(
        string table,
        string columnList,
        string valueList,
        IReadOnlyList<(string Name, string Quoted, string ValueSql, bool IsPk, bool AllowUpdate)> pkCols,
        IReadOnlyList<(string Name, string Quoted, string ValueSql, bool IsPk, bool AllowUpdate)> updateCols)
    {
        var pkList = string.Join(", ", pkCols.Select(c => c.Quoted));
        if (updateCols.Count == 0)
        {
            return $"INSERT INTO {table} ({columnList}) VALUES ({valueList}) ON CONFLICT ({pkList}) DO NOTHING";
        }

        var setClause = string.Join(", ", updateCols.Select(c => $"{c.Quoted} = {c.ValueSql}"));
        return $"INSERT INTO {table} ({columnList}) VALUES ({valueList}) ON CONFLICT ({pkList}) DO UPDATE SET {setClause}";
    }

    protected static CsvData ReadCsv(LoadDataChange change, SqlGenerationContext context)
    {
        var resolved = change.RelativeToChangelogFile && !string.IsNullOrEmpty(context.ChangeLogPhysicalFilePath)
            ? context.ResourceAccessor!.ResolveRelativePath(context.ChangeLogPhysicalFilePath, change.File)
            : change.File;
        var target = context.ResourceAccessor!.Exists(resolved) ? resolved : change.File;
        var encoding = string.IsNullOrWhiteSpace(change.Encoding) ? Encoding.UTF8 : Encoding.GetEncoding(change.Encoding);
        var content = context.ResourceAccessor.ReadAllText(target, encoding);
        var sep = string.IsNullOrEmpty(change.Separator) ? ',' : change.Separator[0];
        var quote = string.IsNullOrEmpty(change.QuoteChar) ? '"' : change.QuoteChar[0];
        return context.CsvReader!.Read(content, sep, quote, change.CommentLineStartsWith);
    }

    protected sealed record ResolvedLoadColumn(
        int SourceIndex,
        string TargetName,
        LoadDataColumnType Type,
        LoadDataColumnConfig? Config,
        bool AllowUpdate);

    protected static List<ResolvedLoadColumn> ResolveLoadDataColumns(
        IReadOnlyList<string> headers,
        IReadOnlyList<LoadDataColumnConfig> configs)
    {
        var result = new List<ResolvedLoadColumn>(headers.Count);
        for (var i = 0; i < headers.Count; i++)
        {
            var header = headers[i];
            var cfg = configs.FirstOrDefault(c =>
                (c.Index.HasValue && c.Index.Value == i) ||
                (!string.IsNullOrEmpty(c.Header) && c.Header.Equals(header, StringComparison.OrdinalIgnoreCase)) ||
                (!string.IsNullOrEmpty(c.Name) && c.Name.Equals(header, StringComparison.OrdinalIgnoreCase)));

            var targetName = !string.IsNullOrWhiteSpace(cfg?.Name) ? cfg.Name : header;
            var type = cfg?.Type ?? LoadDataColumnType.String;
            var allowUpdate = cfg?.AllowUpdate ?? true;
            result.Add(new ResolvedLoadColumn(i, targetName, type, cfg, allowUpdate));
        }

        return result;
    }

    protected string FormatLoadDataValue(string? raw, ResolvedLoadColumn mapping, SqlGenerationContext context)
    {
        var cfg = mapping.Config;
        var isNull = raw is null ||
                     raw.Equals("NULL", StringComparison.OrdinalIgnoreCase) ||
                     (cfg?.NullPlaceholder is not null && raw.Equals(cfg.NullPlaceholder, StringComparison.Ordinal));

        if (isNull && cfg is not null)
        {
            if (cfg.DefaultValue is not null || cfg.DefaultValueNumeric is not null ||
                cfg.DefaultValueBoolean.HasValue || cfg.DefaultValueDate is not null ||
                cfg.DefaultValueComputed is not null)
            {
                return FormatDefaultValue(
                    cfg.DefaultValue,
                    cfg.DefaultValueNumeric,
                    cfg.DefaultValueBoolean,
                    cfg.DefaultValueDate,
                    cfg.DefaultValueComputed,
                    null,
                    context);
            }
        }

        if (isNull || raw is null)
        {
            return "NULL";
        }

        if (raw.Length == 0 && mapping.Type != LoadDataColumnType.String)
        {
            return "NULL";
        }

        return FormatLiteral(raw, mapping.Type);
    }

    protected virtual IReadOnlyList<SqlStatement> GenerateRawSql(SqlChange change)
    {
        var split = SqlSplitter.Split(change.Sql, change.SplitStatements, change.StripComments, change.EndDelimiter);
        return split.Select(s => new SqlStatement(s)).ToList();
    }

    protected virtual IReadOnlyList<SqlStatement> GenerateSqlFile(SqlFileChange change, SqlGenerationContext context)
    {
        if (context.ResourceAccessor is null)
        {
            return [];
        }

        var resolved = change.RelativeToChangelogFile && !string.IsNullOrEmpty(context.ChangeLogPhysicalFilePath)
            ? context.ResourceAccessor.ResolveRelativePath(context.ChangeLogPhysicalFilePath, change.Path)
            : change.Path;
        var target = context.ResourceAccessor.Exists(resolved) ? resolved : change.Path;
        var encoding = string.IsNullOrWhiteSpace(change.Encoding) ? Encoding.UTF8 : Encoding.GetEncoding(change.Encoding);
        var content = context.ResourceAccessor.ReadAllText(target, encoding);
        var split = SqlSplitter.Split(content, change.SplitStatements, change.StripComments, change.EndDelimiter);
        return split.Select(s => new SqlStatement(s)).ToList();
    }

    protected virtual IReadOnlyList<SqlStatement> GenerateCustomChange(CustomChange change, SqlGenerationContext context)
    {
        if (context.CustomExtensions is null || !context.CustomExtensions.TryGetChange(change.ClassName, out var impl) || impl is null)
        {
            throw new ConfigurationException($"Custom change '{change.ClassName}' is not registered in CustomExtensionRegistry.");
        }

        return context.IsRollback
            ? impl.GenerateRollbackStatements(change.Params, this, context) ?? []
            : impl.GenerateStatements(change.Params, this, context);
    }

    protected virtual IReadOnlyList<SqlStatement> GenerateAddLookupTable(AddLookupTableChange change, SqlGenerationContext context)
    {
        var q = context.QuotingStrategy;
        var existingTable = FormatQualifiedObject(change.ExistingTableCatalogName, change.ExistingTableSchemaName, change.ExistingTableName, context);
        var newTable = FormatQualifiedObject(change.NewTableCatalogName, change.NewTableSchemaName, change.NewTableName, context);
        var existingCol = QuoteIdentifier(change.ExistingColumnName, q);
        var newCol = QuoteIdentifier(change.NewColumnName, q);
        var dataType = MapDataType(change.NewColumnDataType ?? "VARCHAR(255)");
        var fkName = !string.IsNullOrWhiteSpace(change.ConstraintName)
            ? change.ConstraintName
            : $"FK_{change.ExistingTableName}_{change.NewTableName}";

        var statements = new List<SqlStatement>
        {
            new($"CREATE TABLE {newTable} ({newCol} {dataType} NOT NULL, PRIMARY KEY ({newCol}))"),
            new($"INSERT INTO {newTable} ({newCol}) SELECT DISTINCT {existingCol} FROM {existingTable} WHERE {existingCol} IS NOT NULL")
        };

        statements.AddRange(GenerateAddForeignKeyConstraint(new AddForeignKeyConstraintChange
        {
            BaseTableCatalogName = change.ExistingTableCatalogName,
            BaseTableSchemaName = change.ExistingTableSchemaName,
            BaseTableName = change.ExistingTableName,
            BaseColumnNames = change.ExistingColumnName,
            ReferencedTableCatalogName = change.NewTableCatalogName,
            ReferencedTableSchemaName = change.NewTableSchemaName,
            ReferencedTableName = change.NewTableName,
            ReferencedColumnNames = change.NewColumnName,
            ConstraintName = fkName
        }, context));

        return statements;
    }

    // -------------------------------------------------------------------------
    // Stored Logic Changes
    // -------------------------------------------------------------------------

    protected virtual IReadOnlyList<SqlStatement> GenerateCreateProcedure(CreateProcedureChange change, SqlGenerationContext context) =>
        ResolveStoredLogicSql(change.ProcedureText, change.Path, change.RelativeToChangelogFile, change.Encoding, context, "createProcedure");

    protected virtual IReadOnlyList<SqlStatement> GenerateDropProcedure(DropProcedureChange change, SqlGenerationContext context)
    {
        var name = FormatQualifiedObject(change.CatalogName, change.SchemaName, change.ProcedureName, context);
        return [new SqlStatement($"DROP PROCEDURE {name}")];
    }

    protected virtual IReadOnlyList<SqlStatement> GenerateCreateTrigger(CreateTriggerChange change, SqlGenerationContext context) =>
        ResolveStoredLogicSql(change.TriggerBody, change.Path, change.RelativeToChangelogFile, change.Encoding, context, "createTrigger");

    protected virtual IReadOnlyList<SqlStatement> GenerateDropTrigger(DropTriggerChange change, SqlGenerationContext context)
    {
        var name = FormatQualifiedObject(change.CatalogName, change.SchemaName, change.TriggerName, context);
        return [new SqlStatement($"DROP TRIGGER {name}")];
    }

    protected virtual IReadOnlyList<SqlStatement> GenerateCreateFunction(CreateFunctionChange change, SqlGenerationContext context) =>
        ResolveStoredLogicSql(change.FunctionBody, change.Path, change.RelativeToChangelogFile, change.Encoding, context, "createFunction");

    protected virtual IReadOnlyList<SqlStatement> GenerateDropFunction(DropFunctionChange change, SqlGenerationContext context)
    {
        var name = FormatQualifiedObject(change.CatalogName, change.SchemaName, change.FunctionName, context);
        return [new SqlStatement($"DROP FUNCTION {name}")];
    }

    protected virtual IReadOnlyList<SqlStatement> GenerateCreatePackage(CreatePackageChange change, SqlGenerationContext context) =>
        ResolveStoredLogicSql(change.PackageText, change.Path, change.RelativeToChangelogFile, change.Encoding, context, "createPackage");

    protected virtual IReadOnlyList<SqlStatement> GenerateCreatePackageBody(CreatePackageBodyChange change, SqlGenerationContext context) =>
        ResolveStoredLogicSql(change.PackageBodyText, change.Path, change.RelativeToChangelogFile, change.Encoding, context, "createPackageBody");

    protected virtual IReadOnlyList<SqlStatement> GenerateDropPackage(DropPackageChange change, SqlGenerationContext context)
    {
        var name = FormatQualifiedObject(change.CatalogName, change.SchemaName, change.PackageName, context);
        return [new SqlStatement($"DROP PACKAGE {name}")];
    }

    protected virtual IReadOnlyList<SqlStatement> GenerateDropPackageBody(DropPackageBodyChange change, SqlGenerationContext context)
    {
        var name = FormatQualifiedObject(change.CatalogName, change.SchemaName, change.PackageName, context);
        return [new SqlStatement($"DROP PACKAGE BODY {name}")];
    }

    protected static IReadOnlyList<SqlStatement> ResolveStoredLogicSql(
        string? inlineBody,
        string? path,
        bool? relativeToChangelogFile,
        string? encodingName,
        SqlGenerationContext context,
        string changeName)
    {
        string body;
        if (!string.IsNullOrWhiteSpace(inlineBody))
        {
            body = inlineBody;
        }
        else if (!string.IsNullOrWhiteSpace(path) && context.ResourceAccessor is not null)
        {
            var resolved = relativeToChangelogFile == true && !string.IsNullOrEmpty(context.ChangeLogPhysicalFilePath)
                ? context.ResourceAccessor.ResolveRelativePath(context.ChangeLogPhysicalFilePath, path)
                : path;
            var target = context.ResourceAccessor.Exists(resolved) ? resolved : path;
            var encoding = string.IsNullOrWhiteSpace(encodingName) ? Encoding.UTF8 : Encoding.GetEncoding(encodingName);
            body = context.ResourceAccessor.ReadAllText(target, encoding);
        }
        else
        {
            throw new ValidationFailedException($"{changeName} must specify inline SQL text or a path.");
        }

        return [new SqlStatement(body.Trim())];
    }
}
