using System.Globalization;
using System.Security.Cryptography;
using DotSchema.Core.Abstractions;
using DotSchema.Core.Model;
using DotSchema.Core.Sql;

namespace DotSchema.Engine;

/// <summary>
/// Manages the Liquibase-compatible 14-column <c>DATABASECHANGELOG</c> tracking table.
/// </summary>
public sealed class ChangeLogHistoryService
{
    public const string LiquibaseVersion = "4.29.2";

    public static string GenerateDeploymentId()
    {
        Span<byte> bytes = stackalloc byte[5];
        RandomNumberGenerator.Fill(bytes);
        var numeric = Math.Abs(BitConverter.ToInt64([bytes[0], bytes[1], bytes[2], bytes[3], bytes[4], 0, 0, 0]));
        return (numeric % 10_000_000_000L).ToString("D10", CultureInfo.InvariantCulture);
    }

    public string GetQualifiedTableName(DotSchemaConfiguration config, IDatabaseDialect dialect)
    {
        var schema = config.LiquibaseSchemaName ?? config.DefaultSchemaName;
        var catalog = config.LiquibaseCatalogName ?? config.DefaultCatalogName;
        return dialect.FormatTableName(catalog, schema, config.ChangeLogTableName);
    }

    public async Task EnsureTableExistsAsync(
        IDatabaseConnection connection,
        IDatabaseDialect dialect,
        ISchemaIntrospector introspector,
        DotSchemaConfiguration config,
        CancellationToken ct = default)
    {
        var schema = config.LiquibaseSchemaName ?? config.DefaultSchemaName;
        var exists = await introspector.TableExistsAsync(connection, schema, config.ChangeLogTableName, ct);
        if (exists)
        {
            return;
        }

        var statements = dialect.GenerateCreateChangeLogTableSql(config.ChangeLogTableName, schema);
        foreach (var stmt in statements)
        {
            await connection.ExecuteNonQueryAsync(stmt.Sql, stmt.Parameters, transaction: null, ct);
        }
    }

    public IReadOnlyList<SqlStatement> GetCreateTableSql(DotSchemaConfiguration config, IDatabaseDialect dialect)
    {
        var schema = config.LiquibaseSchemaName ?? config.DefaultSchemaName;
        return dialect.GenerateCreateChangeLogTableSql(config.ChangeLogTableName, schema);
    }

    public async Task<IReadOnlyList<RanChangeSet>> GetRanChangeSetsAsync(
        IDatabaseConnection connection,
        IDatabaseDialect dialect,
        DotSchemaConfiguration config,
        IDatabaseTransaction? transaction = null,
        CancellationToken ct = default)
    {
        var table = GetQualifiedTableName(config, dialect);
        var sql =
            $"SELECT {dialect.QuoteIdentifier("ID")}, " +
            $"{dialect.QuoteIdentifier("AUTHOR")}, " +
            $"{dialect.QuoteIdentifier("FILENAME")}, " +
            $"{dialect.QuoteIdentifier("DATEEXECUTED")}, " +
            $"{dialect.QuoteIdentifier("ORDEREXECUTED")}, " +
            $"{dialect.QuoteIdentifier("EXECTYPE")}, " +
            $"{dialect.QuoteIdentifier("MD5SUM")}, " +
            $"{dialect.QuoteIdentifier("DESCRIPTION")}, " +
            $"{dialect.QuoteIdentifier("COMMENTS")}, " +
            $"{dialect.QuoteIdentifier("TAG")}, " +
            $"{dialect.QuoteIdentifier("LIQUIBASE")}, " +
            $"{dialect.QuoteIdentifier("CONTEXTS")}, " +
            $"{dialect.QuoteIdentifier("LABELS")}, " +
            $"{dialect.QuoteIdentifier("DEPLOYMENT_ID")} " +
            $"FROM {table} " +
            $"ORDER BY {dialect.QuoteIdentifier("ORDEREXECUTED")} ASC, {dialect.QuoteIdentifier("DATEEXECUTED")} ASC";

        var result = await connection.ExecuteQueryAsync(sql, parameters: null, transaction, ct);
        var idIdx = result.GetColumnIndex("ID");
        var authorIdx = result.GetColumnIndex("AUTHOR");
        var fileNameIdx = result.GetColumnIndex("FILENAME");
        var dateIdx = result.GetColumnIndex("DATEEXECUTED");
        var orderIdx = result.GetColumnIndex("ORDEREXECUTED");
        var execTypeIdx = result.GetColumnIndex("EXECTYPE");
        var md5Idx = result.GetColumnIndex("MD5SUM");
        var descIdx = result.GetColumnIndex("DESCRIPTION");
        var commentsIdx = result.GetColumnIndex("COMMENTS");
        var tagIdx = result.GetColumnIndex("TAG");
        var liquibaseIdx = result.GetColumnIndex("LIQUIBASE");
        var contextsIdx = result.GetColumnIndex("CONTEXTS");
        var labelsIdx = result.GetColumnIndex("LABELS");
        var deploymentIdIdx = result.GetColumnIndex("DEPLOYMENT_ID");

        var list = new List<RanChangeSet>(result.Rows.Count);
        for (var i = 0; i < result.Rows.Count; i++)
        {
            var row = result.Rows[i];
            list.Add(new RanChangeSet
            {
                Id = GetStringAt(row, idIdx) ?? string.Empty,
                Author = GetStringAt(row, authorIdx) ?? string.Empty,
                FileName = GetStringAt(row, fileNameIdx) ?? string.Empty,
                DateExecuted = ParseDateTimeOffset(GetValueAt(row, dateIdx)),
                OrderExecuted = GetInt32At(row, orderIdx),
                ExecType = ExecTypeExtensions.ParseExecType(GetStringAt(row, execTypeIdx)),
                Md5Sum = GetStringAt(row, md5Idx),
                Description = GetStringAt(row, descIdx),
                Comments = GetStringAt(row, commentsIdx),
                Tag = GetStringAt(row, tagIdx),
                LiquibaseVersion = GetStringAt(row, liquibaseIdx),
                Contexts = GetStringAt(row, contextsIdx),
                Labels = GetStringAt(row, labelsIdx),
                DeploymentId = GetStringAt(row, deploymentIdIdx)
            });
        }

        return list;
    }

    private static object? GetValueAt(IReadOnlyList<object?> row, int colIndex) =>
        colIndex >= 0 && colIndex < row.Count ? row[colIndex] : null;

    private static string? GetStringAt(IReadOnlyList<object?> row, int colIndex)
    {
        var value = GetValueAt(row, colIndex);
        return value is null || value == DBNull.Value
            ? null
            : value as string ?? Convert.ToString(value, CultureInfo.InvariantCulture);
    }

    private static int GetInt32At(IReadOnlyList<object?> row, int colIndex)
    {
        var value = GetValueAt(row, colIndex);
        if (value is null || value == DBNull.Value)
        {
            return 0;
        }

        return value switch
        {
            int i => i,
            long l => (int)l,
            short s => s,
            byte b => b,
            _ => int.TryParse(Convert.ToString(value, CultureInfo.InvariantCulture), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed)
                ? parsed
                : 0
        };
    }

    public async Task<int> GetNextOrderExecutedAsync(
        IDatabaseConnection connection,
        IDatabaseDialect dialect,
        DotSchemaConfiguration config,
        IDatabaseTransaction? transaction = null,
        CancellationToken ct = default)
    {
        var table = GetQualifiedTableName(config, dialect);
        var sql = $"SELECT MAX({dialect.QuoteIdentifier("ORDEREXECUTED")}) FROM {table}";
        var scalar = await connection.ExecuteScalarAsync(sql, parameters: null, transaction, ct);
        if (scalar is null || scalar == DBNull.Value)
        {
            return 1;
        }

        return scalar switch
        {
            int i => i + 1,
            long l => (int)l + 1,
            short s => s + 1,
            decimal d => (int)d + 1,
            _ => int.TryParse(Convert.ToString(scalar, CultureInfo.InvariantCulture), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed)
                ? parsed + 1
                : 1
        };
    }

    public SqlStatement BuildInsertSql(
        DotSchemaConfiguration config,
        IDatabaseDialect dialect,
        ChangeSet changeSet,
        string checksum,
        ExecType execType,
        int orderExecuted,
        string deploymentId,
        string? description = null,
        string? tag = null,
        DateTimeOffset? dateExecuted = null)
    {
        var table = GetQualifiedTableName(config, dialect);
        var ts = (dateExecuted ?? DateTimeOffset.UtcNow).UtcDateTime.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
        var desc = Truncate(description ?? BuildDescription(changeSet), 255);
        var comments = Truncate(changeSet.Comment, 255);
        var contexts = Truncate(changeSet.Context, 255);
        var labels = Truncate(changeSet.Labels, 255);
        var effectiveTag = tag ?? ExtractTag(changeSet);

        var sql =
            $"INSERT INTO {table} (" +
            $"{dialect.QuoteIdentifier("ID")}, " +
            $"{dialect.QuoteIdentifier("AUTHOR")}, " +
            $"{dialect.QuoteIdentifier("FILENAME")}, " +
            $"{dialect.QuoteIdentifier("DATEEXECUTED")}, " +
            $"{dialect.QuoteIdentifier("ORDEREXECUTED")}, " +
            $"{dialect.QuoteIdentifier("EXECTYPE")}, " +
            $"{dialect.QuoteIdentifier("MD5SUM")}, " +
            $"{dialect.QuoteIdentifier("DESCRIPTION")}, " +
            $"{dialect.QuoteIdentifier("COMMENTS")}, " +
            $"{dialect.QuoteIdentifier("TAG")}, " +
            $"{dialect.QuoteIdentifier("LIQUIBASE")}, " +
            $"{dialect.QuoteIdentifier("CONTEXTS")}, " +
            $"{dialect.QuoteIdentifier("LABELS")}, " +
            $"{dialect.QuoteIdentifier("DEPLOYMENT_ID")}) VALUES (" +
            $"{dialect.FormatLiteral(changeSet.Id)}, " +
            $"{dialect.FormatLiteral(changeSet.Author)}, " +
            $"{dialect.FormatLiteral(changeSet.EffectiveFilePath)}, " +
            $"{dialect.FormatLiteral(ts, Core.Changes.LoadDataColumnType.Date)}, " +
            $"{orderExecuted.ToString(CultureInfo.InvariantCulture)}, " +
            $"{dialect.FormatLiteral(execType.ToLiquibaseString())}, " +
            $"{dialect.FormatLiteral(checksum)}, " +
            $"{dialect.FormatLiteral(desc)}, " +
            $"{dialect.FormatLiteral(comments)}, " +
            $"{dialect.FormatLiteral(effectiveTag)}, " +
            $"{dialect.FormatLiteral(LiquibaseVersion)}, " +
            $"{dialect.FormatLiteral(contexts)}, " +
            $"{dialect.FormatLiteral(labels)}, " +
            $"{dialect.FormatLiteral(deploymentId)})";

        return new SqlStatement(sql);
    }

    public SqlStatement BuildUpdateReranSql(
        DotSchemaConfiguration config,
        IDatabaseDialect dialect,
        ChangeSet changeSet,
        string checksum,
        ExecType execType,
        int orderExecuted,
        string deploymentId,
        string? tag = null,
        DateTimeOffset? dateExecuted = null)
    {
        var table = GetQualifiedTableName(config, dialect);
        var ts = (dateExecuted ?? DateTimeOffset.UtcNow).UtcDateTime.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
        var effectiveTag = tag ?? ExtractTag(changeSet);
        var desc = Truncate(BuildDescription(changeSet), 255);
        var comments = Truncate(changeSet.Comment, 255);

        var tagClause = effectiveTag is not null
            ? $", {dialect.QuoteIdentifier("TAG")} = {dialect.FormatLiteral(effectiveTag)}"
            : string.Empty;

        var sql =
            $"UPDATE {table} SET " +
            $"{dialect.QuoteIdentifier("DATEEXECUTED")} = {dialect.FormatLiteral(ts, Core.Changes.LoadDataColumnType.Date)}, " +
            $"{dialect.QuoteIdentifier("ORDEREXECUTED")} = {orderExecuted.ToString(CultureInfo.InvariantCulture)}, " +
            $"{dialect.QuoteIdentifier("EXECTYPE")} = {dialect.FormatLiteral(execType.ToLiquibaseString())}, " +
            $"{dialect.QuoteIdentifier("MD5SUM")} = {dialect.FormatLiteral(checksum)}, " +
            $"{dialect.QuoteIdentifier("DESCRIPTION")} = {dialect.FormatLiteral(desc)}, " +
            $"{dialect.QuoteIdentifier("COMMENTS")} = {dialect.FormatLiteral(comments)}, " +
            $"{dialect.QuoteIdentifier("LIQUIBASE")} = {dialect.FormatLiteral(LiquibaseVersion)}, " +
            $"{dialect.QuoteIdentifier("DEPLOYMENT_ID")} = {dialect.FormatLiteral(deploymentId)}" +
            tagClause +
            $" WHERE {dialect.QuoteIdentifier("ID")} = {dialect.FormatLiteral(changeSet.Id)}" +
            $" AND {dialect.QuoteIdentifier("AUTHOR")} = {dialect.FormatLiteral(changeSet.Author)}" +
            $" AND {dialect.QuoteIdentifier("FILENAME")} = {dialect.FormatLiteral(changeSet.EffectiveFilePath)}";

        return new SqlStatement(sql);
    }

    public SqlStatement BuildUpdateChecksumSql(
        DotSchemaConfiguration config,
        IDatabaseDialect dialect,
        string id,
        string author,
        string fileName,
        string checksum)
    {
        var table = GetQualifiedTableName(config, dialect);
        var sql =
            $"UPDATE {table} SET {dialect.QuoteIdentifier("MD5SUM")} = {dialect.FormatLiteral(checksum)}" +
            $" WHERE {dialect.QuoteIdentifier("ID")} = {dialect.FormatLiteral(id)}" +
            $" AND {dialect.QuoteIdentifier("AUTHOR")} = {dialect.FormatLiteral(author)}" +
            $" AND {dialect.QuoteIdentifier("FILENAME")} = {dialect.FormatLiteral(fileName)}";
        return new SqlStatement(sql);
    }

    public SqlStatement BuildDeleteSql(
        DotSchemaConfiguration config,
        IDatabaseDialect dialect,
        string id,
        string author,
        string fileName)
    {
        var table = GetQualifiedTableName(config, dialect);
        var sql =
            $"DELETE FROM {table}" +
            $" WHERE {dialect.QuoteIdentifier("ID")} = {dialect.FormatLiteral(id)}" +
            $" AND {dialect.QuoteIdentifier("AUTHOR")} = {dialect.FormatLiteral(author)}" +
            $" AND {dialect.QuoteIdentifier("FILENAME")} = {dialect.FormatLiteral(fileName)}";
        return new SqlStatement(sql);
    }

    public SqlStatement BuildClearChecksumsSql(DotSchemaConfiguration config, IDatabaseDialect dialect)
    {
        var table = GetQualifiedTableName(config, dialect);
        return new SqlStatement($"UPDATE {table} SET {dialect.QuoteIdentifier("MD5SUM")} = NULL");
    }

    public SqlStatement BuildTagSql(
        DotSchemaConfiguration config,
        IDatabaseDialect dialect,
        RanChangeSet latest,
        string tag)
    {
        var table = GetQualifiedTableName(config, dialect);
        var sql =
            $"UPDATE {table} SET {dialect.QuoteIdentifier("TAG")} = {dialect.FormatLiteral(tag)}" +
            $" WHERE {dialect.QuoteIdentifier("ID")} = {dialect.FormatLiteral(latest.Id)}" +
            $" AND {dialect.QuoteIdentifier("AUTHOR")} = {dialect.FormatLiteral(latest.Author)}" +
            $" AND {dialect.QuoteIdentifier("FILENAME")} = {dialect.FormatLiteral(latest.FileName)}";
        return new SqlStatement(sql);
    }

    public async Task RecordExecutedAsync(
        IDatabaseConnection connection,
        IDatabaseDialect dialect,
        DotSchemaConfiguration config,
        ChangeSet changeSet,
        string checksum,
        ExecType execType,
        int orderExecuted,
        string deploymentId,
        bool alreadyExists,
        string? description = null,
        string? tag = null,
        IDatabaseTransaction? transaction = null,
        CancellationToken ct = default)
    {
        var stmt = alreadyExists
            ? BuildUpdateReranSql(config, dialect, changeSet, checksum, execType, orderExecuted, deploymentId, tag)
            : BuildInsertSql(config, dialect, changeSet, checksum, execType, orderExecuted, deploymentId, description, tag);
        await connection.ExecuteNonQueryAsync(stmt.Sql, stmt.Parameters, transaction, ct);
    }

    public async Task UpdateChecksumAsync(
        IDatabaseConnection connection,
        IDatabaseDialect dialect,
        DotSchemaConfiguration config,
        RanChangeSet ran,
        string newChecksum,
        IDatabaseTransaction? transaction = null,
        CancellationToken ct = default)
    {
        var stmt = BuildUpdateChecksumSql(config, dialect, ran.Id, ran.Author, ran.FileName, newChecksum);
        await connection.ExecuteNonQueryAsync(stmt.Sql, stmt.Parameters, transaction, ct);
    }

    public async Task RemoveChangeSetAsync(
        IDatabaseConnection connection,
        IDatabaseDialect dialect,
        DotSchemaConfiguration config,
        RanChangeSet ran,
        IDatabaseTransaction? transaction = null,
        CancellationToken ct = default)
    {
        var stmt = BuildDeleteSql(config, dialect, ran.Id, ran.Author, ran.FileName);
        await connection.ExecuteNonQueryAsync(stmt.Sql, stmt.Parameters, transaction, ct);
    }

    public async Task ClearChecksumsAsync(
        IDatabaseConnection connection,
        IDatabaseDialect dialect,
        DotSchemaConfiguration config,
        CancellationToken ct = default)
    {
        var stmt = BuildClearChecksumsSql(config, dialect);
        await connection.ExecuteNonQueryAsync(stmt.Sql, stmt.Parameters, transaction: null, ct);
    }

    public async Task<OperationResult> TagAsync(
        IDatabaseConnection connection,
        IDatabaseDialect dialect,
        DotSchemaConfiguration config,
        string tag,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tag);
        var ran = await GetRanChangeSetsAsync(connection, dialect, config, ct: ct);
        if (ran.Count == 0)
        {
            var table = GetQualifiedTableName(config, dialect);
            var ts = DateTimeOffset.UtcNow.UtcDateTime.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
            var insertSql =
                $"INSERT INTO {table} (" +
                $"{dialect.QuoteIdentifier("ID")}, " +
                $"{dialect.QuoteIdentifier("AUTHOR")}, " +
                $"{dialect.QuoteIdentifier("FILENAME")}, " +
                $"{dialect.QuoteIdentifier("DATEEXECUTED")}, " +
                $"{dialect.QuoteIdentifier("ORDEREXECUTED")}, " +
                $"{dialect.QuoteIdentifier("EXECTYPE")}, " +
                $"{dialect.QuoteIdentifier("DESCRIPTION")}, " +
                $"{dialect.QuoteIdentifier("TAG")}, " +
                $"{dialect.QuoteIdentifier("LIQUIBASE")}, " +
                $"{dialect.QuoteIdentifier("DEPLOYMENT_ID")}) VALUES (" +
                $"{dialect.FormatLiteral($"tag-{tag}")}, " +
                $"{dialect.FormatLiteral("dotschema")}, " +
                $"{dialect.FormatLiteral("dotschema")}, " +
                $"{dialect.FormatLiteral(ts, Core.Changes.LoadDataColumnType.Date)}, " +
                "1, " +
                $"{dialect.FormatLiteral(ExecType.Executed.ToLiquibaseString())}, " +
                $"{dialect.FormatLiteral($"Tag Database: {tag}")}, " +
                $"{dialect.FormatLiteral(tag)}, " +
                $"{dialect.FormatLiteral(LiquibaseVersion)}, " +
                $"{dialect.FormatLiteral(GenerateDeploymentId())})";
            await connection.ExecuteNonQueryAsync(insertSql, ct: ct);
            return new OperationResult(true, $"Successfully tagged empty database with '{tag}'.");
        }

        var latest = ran[^1];
        var stmt = BuildTagSql(config, dialect, latest, tag);
        await connection.ExecuteNonQueryAsync(stmt.Sql, stmt.Parameters, transaction: null, ct);
        return new OperationResult(true, $"Successfully tagged '{latest.Key}' with '{tag}'.");
    }

    public async Task<bool> TagExistsAsync(
        IDatabaseConnection connection,
        IDatabaseDialect dialect,
        DotSchemaConfiguration config,
        string tag,
        CancellationToken ct = default)
    {
        var table = GetQualifiedTableName(config, dialect);
        var sql = $"SELECT COUNT(*) FROM {table} WHERE {dialect.QuoteIdentifier("TAG")} = {dialect.FormatLiteral(tag)}";
        var scalar = await connection.ExecuteScalarAsync(sql, ct: ct);
        return scalar switch
        {
            long l => l > 0,
            int i => i > 0,
            short s => s > 0,
            decimal d => d > 0,
            _ => long.TryParse(Convert.ToString(scalar, CultureInfo.InvariantCulture), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) && parsed > 0
        };
    }

    public static string BuildDescription(ChangeSet changeSet)
    {
        var count = changeSet.Changes.Count;
        if (count == 0)
        {
            return "empty";
        }

        if (count == 1)
        {
            return changeSet.Changes[0].Description;
        }

        var parts = new string[count];
        for (var i = 0; i < count; i++)
        {
            parts[i] = changeSet.Changes[i].Description;
        }

        return string.Join("; ", parts);
    }

    public static string? ExtractTag(ChangeSet changeSet)
    {
        string? tag = null;
        foreach (var change in changeSet.Changes)
        {
            if (change is Core.Changes.TagDatabaseChange tagChange)
            {
                tag = tagChange.Tag;
            }
        }

        return tag;
    }

    private static DateTimeOffset ParseDateTimeOffset(object? raw)
    {
        if (raw is null || raw == DBNull.Value)
        {
            return DateTimeOffset.MinValue;
        }

        if (raw is DateTimeOffset dto)
        {
            return dto;
        }

        if (raw is DateTime dt)
        {
            return dt.Kind == DateTimeKind.Unspecified
                ? new DateTimeOffset(DateTime.SpecifyKind(dt, DateTimeKind.Utc))
                : new DateTimeOffset(dt);
        }

        var text = Convert.ToString(raw, CultureInfo.InvariantCulture);
        if (string.IsNullOrWhiteSpace(text))
        {
            return DateTimeOffset.MinValue;
        }

        if (DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var parsed))
        {
            return parsed;
        }

        return DateTimeOffset.MinValue;
    }

    private static string? Truncate(string? value, int maxLength)
    {
        if (value is null || value.Length <= maxLength)
        {
            return value;
        }

        return value[..maxLength];
    }
}
