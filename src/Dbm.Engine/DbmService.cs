using System.Text;
using Dbm.Core.Abstractions;
using Dbm.Core.Changes;
using Dbm.Core.Checksum;
using Dbm.Core.Exceptions;
using Dbm.Core.Expressions;
using Dbm.Core.Model;
using Dbm.Core.Snapshot;
using Dbm.Core.Sql;

namespace Dbm.Engine;

/// <summary>
/// Primary zero-reflection, .NET 11 Native AOT compatible implementation of <see cref="IDbmService"/>.
/// </summary>
public sealed class DbmService : IDbmService
{
    private readonly ParserServices _parsers;
    private readonly DialectServices _dialects;
    private readonly CustomExtensionRegistry? _customExtensions;

    private readonly ChangeLogHistoryService _historyService;
    private readonly LockService _lockService;
    private readonly PreconditionEvaluator _preconditionEvaluator;
    private readonly ChangeSetExecutor _executor;
    private readonly RollbackEngine _rollbackEngine;
    private readonly SnapshotService _snapshotService;
    private readonly DiffEngine _diffEngine;
    private readonly DiffToChangeLogGenerator _diffToChangeLogGenerator;
    private readonly DbDocGenerator _dbDocGenerator;
    private readonly QualityChecksEngine _checksEngine;
    private readonly FlowRunner _flowRunner;

    public DbmService(
        ParserServices parsers,
        DialectServices dialects,
        CustomExtensionRegistry? customExtensions = null)
    {
        _parsers = parsers ?? throw new ArgumentNullException(nameof(parsers));
        _dialects = dialects ?? throw new ArgumentNullException(nameof(dialects));
        _customExtensions = customExtensions;

        _historyService = new ChangeLogHistoryService();
        _lockService = new LockService();
        _preconditionEvaluator = new PreconditionEvaluator();
        _executor = new ChangeSetExecutor(_historyService, _lockService, _preconditionEvaluator, _customExtensions);
        _rollbackEngine = new RollbackEngine(_historyService, _lockService, _executor, _dialects.AutoRollbackGenerator);
        _snapshotService = new SnapshotService();
        _diffEngine = new DiffEngine();
        _diffToChangeLogGenerator = new DiffToChangeLogGenerator(_diffEngine);
        _dbDocGenerator = new DbDocGenerator();
        _checksEngine = new QualityChecksEngine();
        _flowRunner = new FlowRunner();
    }

    // ─── Update Commands ─────────────────────────────────────────────────────

    public Task<UpdateResult> UpdateAsync(UpdateRequest request, CancellationToken ct = default) =>
        RunUpdateAsync(request.Config, new ExecutionOptions(), ct);

    public Task<SqlOutputResult> UpdateSqlAsync(UpdateRequest request, CancellationToken ct = default) =>
        RunUpdateSqlAsync(request.Config, new ExecutionOptions { DryRunSql = true }, ct);

    public Task<UpdateResult> UpdateCountAsync(UpdateCountRequest request, CancellationToken ct = default) =>
        RunUpdateAsync(request.Config, new ExecutionOptions { MaxCount = request.Count }, ct);

    public Task<SqlOutputResult> UpdateCountSqlAsync(UpdateCountRequest request, CancellationToken ct = default) =>
        RunUpdateSqlAsync(request.Config, new ExecutionOptions { MaxCount = request.Count, DryRunSql = true }, ct);

    public Task<UpdateResult> UpdateToTagAsync(UpdateToTagRequest request, CancellationToken ct = default) =>
        RunUpdateAsync(request.Config, new ExecutionOptions { ToTag = request.Tag }, ct);

    public Task<SqlOutputResult> UpdateToTagSqlAsync(UpdateToTagRequest request, CancellationToken ct = default) =>
        RunUpdateSqlAsync(request.Config, new ExecutionOptions { ToTag = request.Tag, DryRunSql = true }, ct);

    public Task<UpdateResult> UpdateOneChangeSetAsync(UpdateOneChangeSetRequest request, CancellationToken ct = default) =>
        RunUpdateAsync(request.Config, new ExecutionOptions
        {
            TargetChangeSetId = request.ChangeSetId,
            TargetChangeSetAuthor = request.ChangeSetAuthor,
            TargetChangeSetPath = request.ChangeSetPath
        }, ct);

    public Task<SqlOutputResult> UpdateOneChangeSetSqlAsync(UpdateOneChangeSetRequest request, CancellationToken ct = default) =>
        RunUpdateSqlAsync(request.Config, new ExecutionOptions
        {
            TargetChangeSetId = request.ChangeSetId,
            TargetChangeSetAuthor = request.ChangeSetAuthor,
            TargetChangeSetPath = request.ChangeSetPath,
            DryRunSql = true
        }, ct);

    public async Task<UpdateResult> UpdateTestingRollbackAsync(UpdateRequest request, CancellationToken ct = default)
    {
        var (dialect, introspector, connection) = await OpenConnectionAsync(request.Config, ct);
        await using var _ = connection;
        var props = BuildProperties(request.Config);
        var changeLog = LoadChangeLog(request.Config, dialect.Name, props);
        return await _rollbackEngine.UpdateTestingRollbackAsync(
            changeLog, connection, dialect, introspector, _parsers.ResourceAccessor, _parsers.CsvReader, request.Config, props, ct);
    }

    // ─── Rollback Commands ───────────────────────────────────────────────────

    public async Task<RollbackResult> RollbackAsync(RollbackToTagRequest request, CancellationToken ct = default)
    {
        var (dialect, introspector, connection) = await OpenConnectionAsync(request.Config, ct);
        await using var _ = connection;
        var props = BuildProperties(request.Config);
        var changeLog = LoadChangeLog(request.Config, dialect.Name, props);
        var (result, _) = await _rollbackEngine.RollbackToTagAsync(
            changeLog, request.Tag, connection, dialect, introspector, _parsers.ResourceAccessor, _parsers.CsvReader, request.Config, props, dryRunSql: false, ct);
        return result;
    }

    public async Task<SqlOutputResult> RollbackSqlAsync(RollbackToTagRequest request, CancellationToken ct = default)
    {
        var (dialect, introspector, connection) = await OpenConnectionAsync(request.Config, ct);
        await using var _ = connection;
        var props = BuildProperties(request.Config);
        var changeLog = LoadChangeLog(request.Config, dialect.Name, props);
        var (result, sql) = await _rollbackEngine.RollbackToTagAsync(
            changeLog, request.Tag, connection, dialect, introspector, _parsers.ResourceAccessor, _parsers.CsvReader, request.Config, props, dryRunSql: true, ct);
        return new SqlOutputResult(sql ?? string.Empty, result.RolledBackChangeSets);
    }

    public async Task<RollbackResult> RollbackCountAsync(RollbackCountRequest request, CancellationToken ct = default)
    {
        var (dialect, introspector, connection) = await OpenConnectionAsync(request.Config, ct);
        await using var _ = connection;
        var props = BuildProperties(request.Config);
        var changeLog = LoadChangeLog(request.Config, dialect.Name, props);
        var (result, _) = await _rollbackEngine.RollbackCountAsync(
            changeLog, request.Count, connection, dialect, introspector, _parsers.ResourceAccessor, _parsers.CsvReader, request.Config, props, dryRunSql: false, ct);
        return result;
    }

    public async Task<SqlOutputResult> RollbackCountSqlAsync(RollbackCountRequest request, CancellationToken ct = default)
    {
        var (dialect, introspector, connection) = await OpenConnectionAsync(request.Config, ct);
        await using var _ = connection;
        var props = BuildProperties(request.Config);
        var changeLog = LoadChangeLog(request.Config, dialect.Name, props);
        var (result, sql) = await _rollbackEngine.RollbackCountAsync(
            changeLog, request.Count, connection, dialect, introspector, _parsers.ResourceAccessor, _parsers.CsvReader, request.Config, props, dryRunSql: true, ct);
        return new SqlOutputResult(sql ?? string.Empty, result.RolledBackChangeSets);
    }

    public async Task<RollbackResult> RollbackToDateAsync(RollbackToDateRequest request, CancellationToken ct = default)
    {
        var (dialect, introspector, connection) = await OpenConnectionAsync(request.Config, ct);
        await using var _ = connection;
        var props = BuildProperties(request.Config);
        var changeLog = LoadChangeLog(request.Config, dialect.Name, props);
        var (result, _) = await _rollbackEngine.RollbackToDateAsync(
            changeLog, request.Date, connection, dialect, introspector, _parsers.ResourceAccessor, _parsers.CsvReader, request.Config, props, dryRunSql: false, ct);
        return result;
    }

    public async Task<SqlOutputResult> RollbackToDateSqlAsync(RollbackToDateRequest request, CancellationToken ct = default)
    {
        var (dialect, introspector, connection) = await OpenConnectionAsync(request.Config, ct);
        await using var _ = connection;
        var props = BuildProperties(request.Config);
        var changeLog = LoadChangeLog(request.Config, dialect.Name, props);
        var (result, sql) = await _rollbackEngine.RollbackToDateAsync(
            changeLog, request.Date, connection, dialect, introspector, _parsers.ResourceAccessor, _parsers.CsvReader, request.Config, props, dryRunSql: true, ct);
        return new SqlOutputResult(sql ?? string.Empty, result.RolledBackChangeSets);
    }

    public async Task<RollbackResult> RollbackOneChangeSetAsync(RollbackOneChangeSetRequest request, CancellationToken ct = default)
    {
        var (dialect, introspector, connection) = await OpenConnectionAsync(request.Config, ct);
        await using var _ = connection;
        var props = BuildProperties(request.Config);
        var changeLog = LoadChangeLog(request.Config, dialect.Name, props);
        var (result, _) = await _rollbackEngine.RollbackOneChangeSetAsync(
            changeLog, request, connection, dialect, introspector, _parsers.ResourceAccessor, _parsers.CsvReader, props, dryRunSql: false, ct);
        return result;
    }

    public async Task<SqlOutputResult> RollbackOneChangeSetSqlAsync(RollbackOneChangeSetRequest request, CancellationToken ct = default)
    {
        var (dialect, introspector, connection) = await OpenConnectionAsync(request.Config, ct);
        await using var _ = connection;
        var props = BuildProperties(request.Config);
        var changeLog = LoadChangeLog(request.Config, dialect.Name, props);
        var (result, sql) = await _rollbackEngine.RollbackOneChangeSetAsync(
            changeLog, request, connection, dialect, introspector, _parsers.ResourceAccessor, _parsers.CsvReader, props, dryRunSql: true, ct);
        return new SqlOutputResult(sql ?? string.Empty, result.RolledBackChangeSets);
    }

    public async Task<RollbackResult> RollbackOneUpdateAsync(RollbackOneUpdateRequest request, CancellationToken ct = default)
    {
        var (dialect, introspector, connection) = await OpenConnectionAsync(request.Config, ct);
        await using var _ = connection;
        var props = BuildProperties(request.Config);
        var changeLog = LoadChangeLog(request.Config, dialect.Name, props);
        var (result, _) = await _rollbackEngine.RollbackOneUpdateAsync(
            changeLog, request, connection, dialect, introspector, _parsers.ResourceAccessor, _parsers.CsvReader, props, dryRunSql: false, ct);
        return result;
    }

    public async Task<SqlOutputResult> RollbackOneUpdateSqlAsync(RollbackOneUpdateRequest request, CancellationToken ct = default)
    {
        var (dialect, introspector, connection) = await OpenConnectionAsync(request.Config, ct);
        await using var _ = connection;
        var props = BuildProperties(request.Config);
        var changeLog = LoadChangeLog(request.Config, dialect.Name, props);
        var (result, sql) = await _rollbackEngine.RollbackOneUpdateAsync(
            changeLog, request, connection, dialect, introspector, _parsers.ResourceAccessor, _parsers.CsvReader, props, dryRunSql: true, ct);
        return new SqlOutputResult(sql ?? string.Empty, result.RolledBackChangeSets);
    }

    public async Task<SqlOutputResult> FutureRollbackSqlAsync(FutureRollbackRequest request, CancellationToken ct = default)
    {
        var (dialect, introspector, connection) = await OpenConnectionAsync(request.Config, ct);
        await using var _ = connection;
        var props = BuildProperties(request.Config);
        var changeLog = LoadChangeLog(request.Config, dialect.Name, props);
        return await _rollbackEngine.FutureRollbackSqlAsync(
            changeLog, connection, dialect, introspector, _parsers.ResourceAccessor, _parsers.CsvReader, request.Config, props, ct: ct);
    }

    public async Task<SqlOutputResult> FutureRollbackCountSqlAsync(FutureRollbackCountRequest request, CancellationToken ct = default)
    {
        var (dialect, introspector, connection) = await OpenConnectionAsync(request.Config, ct);
        await using var _ = connection;
        var props = BuildProperties(request.Config);
        var changeLog = LoadChangeLog(request.Config, dialect.Name, props);
        return await _rollbackEngine.FutureRollbackSqlAsync(
            changeLog, connection, dialect, introspector, _parsers.ResourceAccessor, _parsers.CsvReader, request.Config, props, maxCount: request.Count, ct: ct);
    }

    public async Task<SqlOutputResult> FutureRollbackFromTagSqlAsync(FutureRollbackFromTagRequest request, CancellationToken ct = default)
    {
        var (dialect, introspector, connection) = await OpenConnectionAsync(request.Config, ct);
        await using var _ = connection;
        var props = BuildProperties(request.Config);
        var changeLog = LoadChangeLog(request.Config, dialect.Name, props);
        return await _rollbackEngine.FutureRollbackSqlAsync(
            changeLog, connection, dialect, introspector, _parsers.ResourceAccessor, _parsers.CsvReader, request.Config, props, fromTag: request.Tag, ct: ct);
    }

    // ─── Validation, Status, Sync, Tags, Locks, Utilities ────────────────────

    public async Task<ValidationResult> ValidateAsync(DbmConfiguration config, CancellationToken ct = default)
    {
        var errors = new List<string>();
        var warnings = new List<string>();

        var dialectName = ResolveDialectNameOptional(config);
        var props = BuildProperties(config);

        DatabaseChangeLog changeLog;
        try
        {
            changeLog = LoadChangeLog(config, dialectName, props);
        }
        catch (Exception ex)
        {
            return new ValidationResult(false, [ex.Message], warnings);
        }

        // Duplicate changeset key check
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var cs in changeLog.ChangeSets)
        {
            if (!seen.Add(cs.Key))
            {
                errors.Add($"Duplicate changeset identifier found: '{cs.Key}'.");
            }

            foreach (var change in cs.Changes)
            {
                if (change is SqlFileChange sf)
                {
                    var path = ChangeSetExecutor.ResolveAssetPath(_parsers.ResourceAccessor, cs, sf.Path, sf.RelativeToChangelogFile);
                    if (!_parsers.ResourceAccessor.Exists(path))
                    {
                        errors.Add($"ChangeSet '{cs.Key}' references missing sqlFile '{path}'.");
                    }
                }
                else if (change is LoadDataChange ld)
                {
                    var path = ChangeSetExecutor.ResolveAssetPath(_parsers.ResourceAccessor, cs, ld.File, ld.RelativeToChangelogFile);
                    if (!_parsers.ResourceAccessor.Exists(path))
                    {
                        errors.Add($"ChangeSet '{cs.Key}' references missing loadData file '{path}'.");
                    }
                }
                else if (change is CustomChange cc && (_customExtensions is null || !_customExtensions.TryGetChange(cc.ClassName, out _)))
                {
                    warnings.Add($"ChangeSet '{cs.Key}' references unregistered custom change '{cc.ClassName}'.");
                }
            }
        }

        // Validate stored checksums if a database URL is provided
        if (!string.IsNullOrWhiteSpace(config.Url))
        {
            var (dialect, introspector, connection) = await OpenConnectionAsync(config, ct);
            await using var _ = connection;
            var tableExists = await introspector.TableExistsAsync(
                connection,
                config.LiquibaseSchemaName ?? config.DefaultSchemaName,
                config.ChangeLogTableName,
                ct);
            if (tableExists)
            {
                var ran = await _historyService.GetRanChangeSetsAsync(connection, dialect, config, ct: ct);
                var ranMap = ran.ToDictionary(r => r.Key, StringComparer.OrdinalIgnoreCase);
                foreach (var cs in changeLog.ChangeSets)
                {
                    if (!ranMap.TryGetValue(cs.Key, out var existing) || string.IsNullOrWhiteSpace(existing.Md5Sum))
                    {
                        continue;
                    }

                    var computed = CanonicalChecksumCalculator.ComputeChangeSetChecksum(cs);
                    if (!ValidCheckSumMatcher.IsValid(computed, existing.Md5Sum, cs.ValidCheckSums) && !cs.RunOnChange)
                    {
                        if (cs.OnValidationFail == OnValidationFail.MarkRan)
                        {
                            warnings.Add($"Checksum mismatch for '{cs.Key}' (onValidationFail=MARK_RAN): was '{existing.Md5Sum}', now '{computed}'.");
                        }
                        else
                        {
                            errors.Add($"Checksum mismatch for '{cs.Key}': was '{existing.Md5Sum}', now '{computed}'.");
                        }
                    }
                }
            }
        }

        return new ValidationResult(errors.Count == 0, errors, warnings);
    }

    public async Task<StatusResult> StatusAsync(StatusRequest request, CancellationToken ct = default)
    {
        var (dialect, introspector, connection) = await OpenConnectionAsync(request.Config, ct);
        await using var _ = connection;
        var props = BuildProperties(request.Config);
        var changeLog = LoadChangeLog(request.Config, dialect.Name, props);

        var tableExists = await introspector.TableExistsAsync(
            connection,
            request.Config.LiquibaseSchemaName ?? request.Config.DefaultSchemaName,
            request.Config.ChangeLogTableName,
            ct);
        var ran = tableExists
            ? await _historyService.GetRanChangeSetsAsync(connection, dialect, request.Config, ct: ct)
            : [];

        var pending = _executor.GetPendingChangeSets(changeLog, ran, request.Config, dialect.Name);
        var summaries = pending
            .Select(cs => ChangeSetExecutor.ToSummary(cs, CanonicalChecksumCalculator.ComputeChangeSetChecksum(cs)))
            .ToList();

        var summaryText = pending.Count == 0
            ? "Database is up to date."
            : $"{pending.Count} changeset(s) have not been applied to the database.";

        return new StatusResult(pending.Count, summaries, summaryText);
    }

    public async Task<UnexpectedChangeSetsResult> UnexpectedChangeSetsAsync(StatusRequest request, CancellationToken ct = default)
    {
        var (dialect, introspector, connection) = await OpenConnectionAsync(request.Config, ct);
        await using var _ = connection;
        var props = BuildProperties(request.Config);
        var changeLog = LoadChangeLog(request.Config, dialect.Name, props);

        var tableExists = await introspector.TableExistsAsync(
            connection,
            request.Config.LiquibaseSchemaName ?? request.Config.DefaultSchemaName,
            request.Config.ChangeLogTableName,
            ct);
        if (!tableExists)
        {
            return new UnexpectedChangeSetsResult(0, []);
        }

        var ran = await _historyService.GetRanChangeSetsAsync(connection, dialect, request.Config, ct: ct);
        var knownKeys = new HashSet<string>(changeLog.ChangeSets.Select(cs => cs.Key), StringComparer.OrdinalIgnoreCase);
        var unexpected = ran
            .Where(r => !knownKeys.Contains(r.Key) && r.Author != "dbm")
            .Select(r => ChangeSetExecutor.ToSummary(r))
            .ToList();

        return new UnexpectedChangeSetsResult(unexpected.Count, unexpected);
    }

    public async Task<HistoryResult> HistoryAsync(DbmConfiguration config, CancellationToken ct = default)
    {
        var (dialect, introspector, connection) = await OpenConnectionAsync(config, ct);
        await using var _ = connection;
        var tableExists = await introspector.TableExistsAsync(
            connection,
            config.LiquibaseSchemaName ?? config.DefaultSchemaName,
            config.ChangeLogTableName,
            ct);
        if (!tableExists)
        {
            return new HistoryResult([]);
        }

        var ran = await _historyService.GetRanChangeSetsAsync(connection, dialect, config, ct: ct);
        return new HistoryResult(ran);
    }

    public Task<CalculateChecksumResult> CalculateChecksumAsync(CalculateChecksumRequest request, CancellationToken ct = default)
    {
        var props = BuildProperties(request.Config);
        var dialectName = ResolveDialectNameOptional(request.Config);
        var changeLog = LoadChangeLog(request.Config, dialectName, props);

        var parts = request.ChangeSetIdentifier.Split("::", StringSplitOptions.TrimEntries);
        ChangeSet? match = null;
        if (parts.Length == 3)
        {
            match = changeLog.ChangeSets.FirstOrDefault(cs =>
                string.Equals(cs.EffectiveFilePath, parts[0], StringComparison.OrdinalIgnoreCase) &&
                string.Equals(cs.Id, parts[1], StringComparison.Ordinal) &&
                string.Equals(cs.Author, parts[2], StringComparison.Ordinal));
        }
        else if (parts.Length == 2)
        {
            match = changeLog.ChangeSets.FirstOrDefault(cs =>
                string.Equals(cs.Id, parts[0], StringComparison.Ordinal) &&
                string.Equals(cs.Author, parts[1], StringComparison.Ordinal));
        }
        else
        {
            match = changeLog.ChangeSets.FirstOrDefault(cs =>
                string.Equals(cs.Key, request.ChangeSetIdentifier, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(cs.Id, request.ChangeSetIdentifier, StringComparison.Ordinal));
        }

        if (match is null)
        {
            throw new DbmException($"ChangeSet '{request.ChangeSetIdentifier}' not found in changelog.");
        }

        var checksum = CanonicalChecksumCalculator.ComputeChangeSetChecksum(match);
        return Task.FromResult(new CalculateChecksumResult(match.Key, checksum));
    }

    public async Task<OperationResult> ClearChecksumsAsync(DbmConfiguration config, CancellationToken ct = default)
    {
        var (dialect, introspector, connection) = await OpenConnectionAsync(config, ct);
        await using var _ = connection;
        await _historyService.EnsureTableExistsAsync(connection, dialect, introspector, config, ct);
        await _historyService.ClearChecksumsAsync(connection, dialect, config, ct);
        return new OperationResult(true, $"Cleared checksums in {config.ChangeLogTableName}.");
    }

    public Task<UpdateResult> ChangeLogSyncAsync(UpdateRequest request, CancellationToken ct = default) =>
        RunUpdateAsync(request.Config, new ExecutionOptions { SyncOnly = true }, ct);

    public Task<SqlOutputResult> ChangeLogSyncSqlAsync(UpdateRequest request, CancellationToken ct = default) =>
        RunUpdateSqlAsync(request.Config, new ExecutionOptions { SyncOnly = true, DryRunSql = true }, ct);

    public Task<UpdateResult> ChangeLogSyncCountAsync(UpdateCountRequest request, CancellationToken ct = default) =>
        RunUpdateAsync(request.Config, new ExecutionOptions { SyncOnly = true, MaxCount = request.Count }, ct);

    public Task<SqlOutputResult> ChangeLogSyncCountSqlAsync(UpdateCountRequest request, CancellationToken ct = default) =>
        RunUpdateSqlAsync(request.Config, new ExecutionOptions { SyncOnly = true, MaxCount = request.Count, DryRunSql = true }, ct);

    public Task<UpdateResult> ChangeLogSyncToTagAsync(UpdateToTagRequest request, CancellationToken ct = default) =>
        RunUpdateAsync(request.Config, new ExecutionOptions { SyncOnly = true, ToTag = request.Tag }, ct);

    public Task<SqlOutputResult> ChangeLogSyncToTagSqlAsync(UpdateToTagRequest request, CancellationToken ct = default) =>
        RunUpdateSqlAsync(request.Config, new ExecutionOptions { SyncOnly = true, ToTag = request.Tag, DryRunSql = true }, ct);

    public Task<UpdateResult> MarkNextChangeSetRanAsync(DbmConfiguration config, CancellationToken ct = default) =>
        RunUpdateAsync(config, new ExecutionOptions { SyncOnly = true, MaxCount = 1 }, ct);

    public Task<SqlOutputResult> MarkNextChangeSetRanSqlAsync(DbmConfiguration config, CancellationToken ct = default) =>
        RunUpdateSqlAsync(config, new ExecutionOptions { SyncOnly = true, MaxCount = 1, DryRunSql = true }, ct);

    public async Task<OperationResult> TagAsync(TagRequest request, CancellationToken ct = default)
    {
        var (dialect, introspector, connection) = await OpenConnectionAsync(request.Config, ct);
        await using var _ = connection;
        await _historyService.EnsureTableExistsAsync(connection, dialect, introspector, request.Config, ct);
        return await _historyService.TagAsync(connection, dialect, request.Config, request.Tag, ct);
    }

    public async Task<TagExistsResult> TagExistsAsync(TagRequest request, CancellationToken ct = default)
    {
        var (dialect, introspector, connection) = await OpenConnectionAsync(request.Config, ct);
        await using var _ = connection;
        var tableExists = await introspector.TableExistsAsync(
            connection,
            request.Config.LiquibaseSchemaName ?? request.Config.DefaultSchemaName,
            request.Config.ChangeLogTableName,
            ct);
        if (!tableExists)
        {
            return new TagExistsResult(request.Tag, false);
        }

        var exists = await _historyService.TagExistsAsync(connection, dialect, request.Config, request.Tag, ct);
        return new TagExistsResult(request.Tag, exists);
    }

    public async Task<LocksResult> ListLocksAsync(DbmConfiguration config, CancellationToken ct = default)
    {
        var (dialect, introspector, connection) = await OpenConnectionAsync(config, ct);
        await using var _ = connection;
        var locks = await _lockService.ListLocksAsync(connection, dialect, introspector, config, ct);
        return new LocksResult(locks);
    }

    public async Task<OperationResult> ReleaseLocksAsync(DbmConfiguration config, CancellationToken ct = default)
    {
        var (dialect, introspector, connection) = await OpenConnectionAsync(config, ct);
        await using var _ = connection;
        await _lockService.EnsureLockTableExistsAsync(connection, dialect, introspector, config, ct);
        await _lockService.ReleaseLockAsync(connection, dialect, config, ct);
        return new OperationResult(true, "Successfully released change log lock.");
    }

    public async Task<OperationResult> DropAllAsync(DropAllRequest request, CancellationToken ct = default)
    {
        var (dialect, introspector, connection) = await OpenConnectionAsync(request.Config, ct);
        await using var _ = connection;

        var schemaFilter = string.IsNullOrWhiteSpace(request.Schemas)
            ? (request.Config.DefaultSchemaName is null ? [] : new HashSet<string>(StringComparer.OrdinalIgnoreCase) { request.Config.DefaultSchemaName })
            : new HashSet<string>(request.Schemas.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries), StringComparer.OrdinalIgnoreCase);

        var snapshot = await introspector.SnapshotAsync(connection, request.Config.DefaultSchemaName, ct);
        var dropped = 0;

        foreach (var schema in snapshot.Schemas)
        {
            if (schemaFilter.Count > 0 && !schemaFilter.Contains(schema.Name))
            {
                continue;
            }

            foreach (var view in schema.Views)
            {
                var stmts = dialect.GenerateSql(new DropViewChange { SchemaName = view.SchemaName, ViewName = view.Name, IfExists = true }, new SqlGenerationContext());
                foreach (var stmt in stmts)
                {
                    await connection.ExecuteNonQueryAsync(stmt.Sql, stmt.Parameters, ct: ct);
                }

                dropped++;
            }

            foreach (var table in schema.Tables)
            {
                foreach (var fk in table.ForeignKeys)
                {
                    try
                    {
                        var fkStmts = dialect.GenerateSql(new DropForeignKeyConstraintChange
                        {
                            BaseTableSchemaName = table.SchemaName,
                            BaseTableName = table.Name,
                            ConstraintName = fk.Name
                        }, new SqlGenerationContext());
                        foreach (var stmt in fkStmts)
                        {
                            await connection.ExecuteNonQueryAsync(stmt.Sql, stmt.Parameters, ct: ct);
                        }
                    }
                    catch
                    {
                        // Ignore dialects (e.g. SQLite) where FKs are dropped with the table.
                    }
                }
            }

            foreach (var table in schema.Tables)
            {
                var stmts = dialect.GenerateSql(new DropTableChange { SchemaName = table.SchemaName, TableName = table.Name, CascadeConstraints = true }, new SqlGenerationContext());
                foreach (var stmt in stmts)
                {
                    await connection.ExecuteNonQueryAsync(stmt.Sql, stmt.Parameters, ct: ct);
                }

                dropped++;
            }

            foreach (var seq in schema.Sequences)
            {
                var stmts = dialect.GenerateSql(new DropSequenceChange { SchemaName = seq.SchemaName, SequenceName = seq.Name }, new SqlGenerationContext());
                foreach (var stmt in stmts)
                {
                    await connection.ExecuteNonQueryAsync(stmt.Sql, stmt.Parameters, ct: ct);
                }

                dropped++;
            }
        }

        return new OperationResult(true, $"Dropped {dropped} database object(s).");
    }

    public async Task<ExecuteSqlResult> ExecuteSqlAsync(ExecuteSqlRequest request, CancellationToken ct = default)
    {
        var sqlText = request.Sql;
        if (string.IsNullOrWhiteSpace(sqlText) && !string.IsNullOrWhiteSpace(request.SqlFile))
        {
            if (!_parsers.ResourceAccessor.Exists(request.SqlFile))
            {
                throw new DbmException($"SQL file '{request.SqlFile}' was not found.");
            }

            sqlText = _parsers.ResourceAccessor.ReadAllText(request.SqlFile);
        }

        if (string.IsNullOrWhiteSpace(sqlText))
        {
            throw new ConfigurationException("execute-sql requires either --sql or --sql-file.");
        }

        var (_, _, connection) = await OpenConnectionAsync(request.Config, ct);
        await using var _ = connection;

        var props = BuildProperties(request.Config);
        var statements = SqlSplitter.Split(props.SubstituteRequired(sqlText), splitStatements: true, stripComments: false, endDelimiter: request.Delimiter);
        var output = new List<string>();
        var executed = 0;

        foreach (var stmt in statements)
        {
            ct.ThrowIfCancellationRequested();
            var trimmed = stmt.TrimStart();
            if (trimmed.StartsWith("SELECT", StringComparison.OrdinalIgnoreCase) ||
                trimmed.StartsWith("WITH", StringComparison.OrdinalIgnoreCase) ||
                trimmed.StartsWith("PRAGMA", StringComparison.OrdinalIgnoreCase) ||
                trimmed.StartsWith("SHOW", StringComparison.OrdinalIgnoreCase))
            {
                var qr = await connection.ExecuteQueryAsync(stmt, ct: ct);
                if (qr.Columns.Count > 0)
                {
                    output.Add(string.Join(" | ", qr.Columns));
                    foreach (var row in qr.Rows)
                    {
                        output.Add(string.Join(" | ", row.Select(v => v?.ToString() ?? "NULL")));
                    }
                }
            }
            else
            {
                var affected = await connection.ExecuteNonQueryAsync(stmt, ct: ct);
                output.Add($"Executed ({affected} row(s) affected).");
            }

            executed++;
        }

        return new ExecuteSqlResult(true, executed, output);
    }

    // ─── Snapshot, Diff, Generate, DbDoc, Checks, Flow, Convert ──────────────

    public async Task<SnapshotResult> SnapshotAsync(SnapshotRequest request, CancellationToken ct = default)
    {
        var (_, introspector, connection) = await OpenConnectionAsync(request.Config, ct);
        await using var _ = connection;
        var schema = request.Schemas?.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault()
                     ?? request.Config.DefaultSchemaName;
        return await _snapshotService.CaptureAsync(connection, introspector, schema, request.Format, ct);
    }

    public async Task<SnapshotResult> SnapshotReferenceAsync(SnapshotRequest request, CancellationToken ct = default)
    {
        var refConfig = BuildReferenceConfig(request.Config);
        return await SnapshotAsync(request with { Config = refConfig }, ct);
    }

    public async Task<DiffResult> DiffAsync(DiffRequest request, CancellationToken ct = default)
    {
        var refConfig = BuildReferenceConfig(request.Config);
        var (_, refIntro, refConn) = await OpenConnectionAsync(refConfig, ct);
        await using var _ref = refConn;
        var (_, tgtIntro, tgtConn) = await OpenConnectionAsync(request.Config, ct);
        await using var _tgt = tgtConn;

        var refSnap = await refIntro.SnapshotAsync(refConn, refConfig.DefaultSchemaName, ct);
        var tgtSnap = await tgtIntro.SnapshotAsync(tgtConn, request.Config.DefaultSchemaName, ct);
        var diffTypes = DiffTypesParser.Parse(request.DiffTypes);

        return _diffEngine.Compare(refSnap, tgtSnap, diffTypes, request.Config.ChangeLogTableName, request.Config.ChangeLogLockTableName);
    }

    public async Task<ChangeLogGenerationResult> DiffChangeLogAsync(DiffChangeLogRequest request, CancellationToken ct = default)
    {
        var diff = await DiffAsync(new DiffRequest(request.Config, request.DiffTypes), ct);
        var author = string.IsNullOrWhiteSpace(request.Author) ? "dbm" : request.Author;
        var changeLog = _diffToChangeLogGenerator.GenerateChangeLogFromDiff(diff, author, request.OutputChangeLogFile);
        var dialect = ResolveDialect(request.Config);
        return _diffToChangeLogGenerator.SerializeAndWrite(changeLog, request.OutputChangeLogFile, _parsers.SerializerRegistry, dialect);
    }

    public async Task<ChangeLogGenerationResult> GenerateChangeLogAsync(GenerateChangeLogRequest request, CancellationToken ct = default)
    {
        var (dialect, introspector, connection) = await OpenConnectionAsync(request.Config, ct);
        await using var _ = connection;
        var snapshot = await introspector.SnapshotAsync(connection, request.Config.DefaultSchemaName, ct);
        var diffTypes = DiffTypesParser.Parse(request.DiffTypes);
        var author = string.IsNullOrWhiteSpace(request.Author) ? "dbm" : request.Author;
        var changeLog = _diffToChangeLogGenerator.GenerateChangeLogFromSnapshot(snapshot, author, diffTypes, request.OutputChangeLogFile);
        return _diffToChangeLogGenerator.SerializeAndWrite(changeLog, request.OutputChangeLogFile, _parsers.SerializerRegistry, dialect);
    }

    public async Task<DbDocResult> DbDocAsync(DbDocRequest request, CancellationToken ct = default)
    {
        var (dialect, introspector, connection) = await OpenConnectionAsync(request.Config, ct);
        await using var _ = connection;
        var props = BuildProperties(request.Config);
        var changeLog = LoadChangeLog(request.Config, dialect.Name, props);
        var snapshot = await introspector.SnapshotAsync(connection, request.Config.DefaultSchemaName, ct);

        var tableExists = await introspector.TableExistsAsync(
            connection,
            request.Config.LiquibaseSchemaName ?? request.Config.DefaultSchemaName,
            request.Config.ChangeLogTableName,
            ct);
        var ran = tableExists
            ? await _historyService.GetRanChangeSetsAsync(connection, dialect, request.Config, ct: ct)
            : [];

        var pending = _executor.GetPendingChangeSets(changeLog, ran, request.Config, dialect.Name);
        var (_, pendingSql) = await _executor.ExecuteAsync(
            changeLog, connection, dialect, introspector, _parsers.ResourceAccessor, _parsers.CsvReader, request.Config, props,
            new ExecutionOptions { DryRunSql = true }, ct);

        return _dbDocGenerator.Generate(request.OutputDirectory, changeLog, snapshot, ran, pending, pendingSql ?? string.Empty);
    }

    public async Task<ChecksRunResult> ChecksRunAsync(ChecksRunRequest request, CancellationToken ct = default)
    {
        DatabaseChangeLog? changeLog = null;
        DatabaseSnapshot? snapshot = null;

        if (!string.IsNullOrWhiteSpace(request.Config.ChangeLogFile))
        {
            var props = BuildProperties(request.Config);
            changeLog = LoadChangeLog(request.Config, ResolveDialectNameOptional(request.Config), props);
        }

        if (!string.IsNullOrWhiteSpace(request.Config.Url) &&
            request.ChecksScope?.Contains("database", StringComparison.OrdinalIgnoreCase) == true)
        {
            var (_, introspector, connection) = await OpenConnectionAsync(request.Config, ct);
            await using var _ = connection;
            snapshot = await introspector.SnapshotAsync(connection, request.Config.DefaultSchemaName, ct);
        }

        string? settingsFile = null;
        if (request.Config.ChangeLogProperties.TryGetValue("checksSettingsFile", out var sFile) ||
            request.Config.ChangeLogProperties.TryGetValue("checks-settings-file", out sFile))
        {
            settingsFile = sFile;
        }

        return _checksEngine.Run(changeLog, snapshot, _dialects.AutoRollbackGenerator, request.ChecksScope, settingsFile);
    }

    public Task<ChecksListResult> ChecksShowAsync(CancellationToken ct = default) =>
        Task.FromResult(_checksEngine.ListChecks());

    public async Task<FlowResult> FlowAsync(FlowRequest request, CancellationToken ct = default)
    {
        var flow = LoadFlowFile(request.FlowFile);
        var props = BuildProperties(request.Config);
        return await _flowRunner.RunAsync(flow, request.Config, this, props, ct);
    }

    public Task<ValidationResult> FlowValidateAsync(FlowRequest request, CancellationToken ct = default)
    {
        try
        {
            var flow = LoadFlowFile(request.FlowFile);
            return Task.FromResult(_flowRunner.Validate(flow));
        }
        catch (Exception ex)
        {
            return Task.FromResult(new ValidationResult(false, [ex.Message], []));
        }
    }

    public Task<ChangeLogGenerationResult> ConvertChangeLogAsync(ConvertChangeLogRequest request, CancellationToken ct = default)
    {
        var props = BuildProperties(request.Config);
        var dialectName = ResolveDialectNameOptional(request.Config);
        var changeLog = _parsers.ChangeLogLoader.Load(
            request.SourceChangeLogFile,
            _parsers.ResourceAccessor,
            props,
            dialectName,
            string.IsNullOrWhiteSpace(request.Config.Contexts) ? null : BooleanExpressionEvaluator.ParseTermList(request.Config.Contexts),
            request.Config.LabelFilter);

        var dialect = string.IsNullOrWhiteSpace(dialectName) ? null : _dialects.DialectRegistry.GetByName(dialectName);
        var result = _diffToChangeLogGenerator.SerializeAndWrite(
            changeLog,
            request.TargetChangeLogFile,
            _parsers.SerializerRegistry,
            dialect,
            request.TargetFormat);
        return Task.FromResult(result);
    }

    // ─── Internal Helpers ────────────────────────────────────────────────────

    private async Task<UpdateResult> RunUpdateAsync(DbmConfiguration config, ExecutionOptions options, CancellationToken ct)
    {
        var (dialect, introspector, connection) = await OpenConnectionAsync(config, ct);
        await using var _ = connection;
        var props = BuildProperties(config);
        var changeLog = LoadChangeLog(config, dialect.Name, props);
        var (result, _) = await _executor.ExecuteAsync(
            changeLog, connection, dialect, introspector, _parsers.ResourceAccessor, _parsers.CsvReader, config, props, options, ct);
        return result;
    }

    private async Task<SqlOutputResult> RunUpdateSqlAsync(DbmConfiguration config, ExecutionOptions options, CancellationToken ct)
    {
        var (dialect, introspector, connection) = await OpenConnectionAsync(config, ct);
        await using var _ = connection;
        var props = BuildProperties(config);
        var changeLog = LoadChangeLog(config, dialect.Name, props);
        var (result, sql) = await _executor.ExecuteAsync(
            changeLog, connection, dialect, introspector, _parsers.ResourceAccessor, _parsers.CsvReader, config, props, options with { DryRunSql = true }, ct);
        return new SqlOutputResult(sql ?? string.Empty, result.ExecutedChangeSets);
    }

    private async Task<(IDatabaseDialect Dialect, ISchemaIntrospector Introspector, IDatabaseConnection Connection)> OpenConnectionAsync(
        DbmConfiguration config,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(config.Url))
        {
            throw new ConfigurationException("Database URL is required.");
        }

        var dialect = ResolveDialect(config);
        var effectiveUrl = ApplyCredentials(config.Url, config.Username, config.Password, dialect.Name);
        var driver = _dialects.DriverRegistry.GetDriver(effectiveUrl, config.Dialect ?? dialect.Name);
        var introspector = _dialects.IntrospectorRegistry.GetByDialect(dialect.Name);
        var connection = driver.CreateConnection(effectiveUrl);
        await connection.OpenAsync(ct);
        if (!string.IsNullOrWhiteSpace(config.DefaultSchemaName) &&
            !effectiveUrl.TrimStart().StartsWith("offline:", StringComparison.OrdinalIgnoreCase))
        {
            var setSchemaSql = dialect.GenerateSetDefaultSchemaSql(config.DefaultSchemaName);
            if (!string.IsNullOrWhiteSpace(setSchemaSql))
            {
                await connection.ExecuteNonQueryAsync(setSchemaSql, ct: ct);
            }
        }

        return (dialect, introspector, connection);
    }

    internal static string ApplyCredentials(string url, string? username, string? password, string dialectName)
    {
        var hasUser = !string.IsNullOrEmpty(username);
        var hasPass = !string.IsNullOrEmpty(password);
        if (!hasUser && !hasPass)
        {
            return url;
        }

        var trimmed = url.Trim();
        if (trimmed.StartsWith("offline:", StringComparison.OrdinalIgnoreCase))
        {
            return url;
        }

        if (trimmed.StartsWith("jdbc:", StringComparison.OrdinalIgnoreCase))
        {
            if (trimmed.StartsWith("jdbc:sqlserver:", StringComparison.OrdinalIgnoreCase) ||
                trimmed.StartsWith("jdbc:mssql:", StringComparison.OrdinalIgnoreCase))
            {
                var sb = new StringBuilder(trimmed);
                if (hasUser && !HasConnectionKey(trimmed, ';', "user", "username", "uid"))
                {
                    if (!trimmed.EndsWith(';')) sb.Append(';');
                    sb.Append("user=").Append(username);
                }

                if (hasPass && !HasConnectionKey(trimmed, ';', "password", "pwd"))
                {
                    if (sb[^1] != ';') sb.Append(';');
                    sb.Append("password=").Append(password);
                }

                return sb.ToString();
            }

            if (trimmed.StartsWith("jdbc:sqlite:", StringComparison.OrdinalIgnoreCase))
            {
                if (!hasPass || HasConnectionKey(trimmed, '&', "password", "pwd"))
                {
                    return url;
                }

                var sep = trimmed.Contains('?') ? '&' : '?';
                return $"{trimmed}{sep}password={Uri.EscapeDataString(password!)}";
            }

            if (trimmed.StartsWith("jdbc:oracle:", StringComparison.OrdinalIgnoreCase))
            {
                return url;
            }

            var jdbcParts = new List<string>(2);
            if (hasUser && !HasConnectionKey(trimmed, '&', "user", "username", "uid"))
            {
                jdbcParts.Add($"user={Uri.EscapeDataString(username!)}");
            }

            if (hasPass && !HasConnectionKey(trimmed, '&', "password", "pwd"))
            {
                jdbcParts.Add($"password={Uri.EscapeDataString(password!)}");
            }

            if (jdbcParts.Count == 0)
            {
                return url;
            }

            var separator = trimmed.Contains('?') ? '&' : '?';
            return $"{trimmed}{separator}{string.Join('&', jdbcParts)}";
        }

        // Native ADO.NET connection string
        var nativeSb = new StringBuilder(trimmed);
        if (hasUser && !HasConnectionKey(trimmed, ';', "user", "username", "user id", "userid", "uid"))
        {
            if (nativeSb.Length > 0 && nativeSb[^1] != ';') nativeSb.Append(';');
            var userKey = dialectName.Equals("postgresql", StringComparison.OrdinalIgnoreCase) ||
                          dialectName.Equals("cockroachdb", StringComparison.OrdinalIgnoreCase)
                ? "Username"
                : "User Id";
            nativeSb.Append(userKey).Append('=').Append(username);
        }

        if (hasPass && !HasConnectionKey(trimmed, ';', "password", "pwd"))
        {
            if (nativeSb.Length > 0 && nativeSb[^1] != ';') nativeSb.Append(';');
            nativeSb.Append("Password=").Append(password);
        }

        return nativeSb.ToString();
    }

    private static bool HasConnectionKey(string connectionString, char separator, params string[] keys)
    {
        var searchRegion = connectionString;
        if (separator == '&')
        {
            var qIdx = connectionString.IndexOf('?');
            if (qIdx < 0)
            {
                return false;
            }

            searchRegion = connectionString[(qIdx + 1)..];
        }

        foreach (var segment in searchRegion.Split(separator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var eqIdx = segment.IndexOf('=');
            if (eqIdx <= 0) continue;
            var key = segment[..eqIdx].Trim();
            foreach (var candidate in keys)
            {
                if (key.Equals(candidate, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private IDatabaseDialect ResolveDialect(DbmConfiguration config)
    {
        if (!string.IsNullOrWhiteSpace(config.Dialect))
        {
            return _dialects.DialectRegistry.GetByName(config.Dialect);
        }

        if (!string.IsNullOrWhiteSpace(config.Url))
        {
            return _dialects.DialectRegistry.DetectFromConnectionString(config.Url);
        }

        throw new ConfigurationException("Cannot determine database dialect without --dialect or --url.");
    }

    private string? ResolveDialectNameOptional(DbmConfiguration config)
    {
        if (!string.IsNullOrWhiteSpace(config.Dialect))
        {
            return _dialects.DialectRegistry.GetByName(config.Dialect).Name;
        }

        if (!string.IsNullOrWhiteSpace(config.Url))
        {
            return _dialects.DialectRegistry.DetectFromConnectionString(config.Url).Name;
        }

        return null;
    }

    private DatabaseChangeLog LoadChangeLog(DbmConfiguration config, string? dialectName, PropertySubstitutor props)
    {
        if (string.IsNullOrWhiteSpace(config.ChangeLogFile))
        {
            throw new ConfigurationException("ChangeLog file path is required.");
        }

        var contexts = string.IsNullOrWhiteSpace(config.Contexts)
            ? null
            : BooleanExpressionEvaluator.ParseTermList(config.Contexts);

        return _parsers.ChangeLogLoader.Load(
            config.ChangeLogFile,
            _parsers.ResourceAccessor,
            props,
            dialectName,
            contexts,
            config.LabelFilter);
    }

    private FlowFile LoadFlowFile(string flowFilePath)
    {
        if (string.IsNullOrWhiteSpace(flowFilePath) || !_parsers.ResourceAccessor.Exists(flowFilePath))
        {
            throw new ConfigurationException($"Flow file '{flowFilePath}' was not found.");
        }

        var content = _parsers.ResourceAccessor.ReadAllText(flowFilePath, Encoding.UTF8);
        return _parsers.FlowFileParser.Parse(content, flowFilePath);
    }

    private PropertySubstitutor BuildProperties(DbmConfiguration config)
    {
        IReadOnlyDictionary<string, string>? defaults = null;
        if (!string.IsNullOrWhiteSpace(config.DefaultsFile) && _parsers.ResourceAccessor.Exists(config.DefaultsFile))
        {
            var text = _parsers.ResourceAccessor.ReadAllText(config.DefaultsFile, Encoding.UTF8);
            defaults = _parsers.PropertiesFileParser.Parse(text);
        }

        return PropertySubstitutor.CreateWithEnvironment(
            cliProperties: config.ChangeLogProperties,
            defaultsProperties: defaults);
    }

    private static DbmConfiguration BuildReferenceConfig(DbmConfiguration config)
    {
        if (string.IsNullOrWhiteSpace(config.ReferenceUrl))
        {
            throw new ConfigurationException("Reference database URL (--reference-url) is required.");
        }

        return config with
        {
            Url = config.ReferenceUrl,
            Username = config.ReferenceUsername,
            Password = config.ReferencePassword,
            Dialect = config.ReferenceDialect,
            DefaultSchemaName = config.ReferenceDefaultSchemaName ?? config.DefaultSchemaName
        };
    }
}
