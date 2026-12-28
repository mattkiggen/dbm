using System.Diagnostics;
using System.Globalization;
using System.Text;
using DotSchema.Core.Abstractions;
using DotSchema.Core.Changes;
using DotSchema.Core.Checksum;
using DotSchema.Core.Exceptions;
using DotSchema.Core.Expressions;
using DotSchema.Core.Model;
using DotSchema.Core.Sql;

namespace DotSchema.Engine;

public sealed record ExecutionOptions
{
    public int? MaxCount { get; init; }
    public string? ToTag { get; init; }
    public string? TargetChangeSetId { get; init; }
    public string? TargetChangeSetAuthor { get; init; }
    public string? TargetChangeSetPath { get; init; }
    public bool SyncOnly { get; init; }
    public bool DryRunSql { get; init; }
}

/// <summary>
/// Filters, validates, generates SQL for, and executes changesets (live or dry-run SQL mode).
/// </summary>
public sealed class ChangeSetExecutor
{
    private readonly ChangeLogHistoryService _historyService;
    private readonly LockService _lockService;
    private readonly PreconditionEvaluator _preconditionEvaluator;
    private readonly CustomExtensionRegistry? _customExtensions;

    public ChangeSetExecutor(
        ChangeLogHistoryService historyService,
        LockService lockService,
        PreconditionEvaluator preconditionEvaluator,
        CustomExtensionRegistry? customExtensions = null)
    {
        _historyService = historyService;
        _lockService = lockService;
        _preconditionEvaluator = preconditionEvaluator;
        _customExtensions = customExtensions;
    }

    public IReadOnlyList<ChangeSet> OrderAndFilterChangeSets(
        DatabaseChangeLog changeLog,
        DotSchemaConfiguration config,
        string dialectName,
        ExecutionOptions? options = null)
    {
        var first = new List<ChangeSet>();
        var normal = new List<ChangeSet>();
        var last = new List<ChangeSet>();

        foreach (var cs in changeLog.ChangeSets)
        {
            if (cs.Ignore)
            {
                continue;
            }

            if (!DbmsMatcher.Matches(cs.Dbms, dialectName))
            {
                continue;
            }

            if (!ContextExpressionEvaluator.Matches(cs.Context, config.Contexts))
            {
                continue;
            }

            if (!LabelExpressionEvaluator.Matches(cs.Labels, config.LabelFilter))
            {
                continue;
            }

            if (options?.TargetChangeSetId is not null)
            {
                var idMatch = string.Equals(cs.Id, options.TargetChangeSetId, StringComparison.Ordinal);
                var authorMatch = options.TargetChangeSetAuthor is null || string.Equals(cs.Author, options.TargetChangeSetAuthor, StringComparison.Ordinal);
                var pathMatch = options.TargetChangeSetPath is null || string.Equals(cs.EffectiveFilePath, options.TargetChangeSetPath, StringComparison.OrdinalIgnoreCase);
                if (!idMatch || !authorMatch || !pathMatch)
                {
                    continue;
                }
            }

            switch (cs.RunOrder)
            {
                case RunOrder.First:
                    first.Add(cs);
                    break;
                case RunOrder.Last:
                    last.Add(cs);
                    break;
                default:
                    normal.Add(cs);
                    break;
            }
        }

        var ordered = new List<ChangeSet>(first.Count + normal.Count + last.Count);
        ordered.AddRange(first);
        ordered.AddRange(normal);
        ordered.AddRange(last);
        return ordered;
    }

    public static IReadOnlyList<ModifySqlRule> CombineModifySqlRules(DatabaseChangeLog changeLog, ChangeSet changeSet)
    {
        if (changeLog.ModifySqlRules.Count == 0)
        {
            return changeSet.ModifySqlRules;
        }

        if (changeSet.ModifySqlRules.Count == 0)
        {
            return changeLog.ModifySqlRules;
        }

        var combined = new List<ModifySqlRule>(changeLog.ModifySqlRules.Count + changeSet.ModifySqlRules.Count);
        combined.AddRange(changeLog.ModifySqlRules);
        combined.AddRange(changeSet.ModifySqlRules);
        return combined;
    }

    public async Task<(UpdateResult Result, string? GeneratedSql)> ExecuteAsync(
        DatabaseChangeLog changeLog,
        IDatabaseConnection connection,
        IDatabaseDialect dialect,
        ISchemaIntrospector introspector,
        IResourceAccessor resourceAccessor,
        ICsvReader csvReader,
        DotSchemaConfiguration config,
        PropertySubstitutor properties,
        ExecutionOptions options,
        CancellationToken ct = default)
    {
        var sw = Stopwatch.StartNew();
        var warnings = new List<string>();
        var executed = new List<ChangeSetSummary>();
        var skipped = new List<ChangeSetSummary>();
        var sqlBuilder = options.DryRunSql ? new StringBuilder() : null;
        var deploymentId = ChangeLogHistoryService.GenerateDeploymentId();

        LockService.LockScope? lockScope = null;
        if (!options.DryRunSql)
        {
            await _historyService.EnsureTableExistsAsync(connection, dialect, introspector, config, ct);
            lockScope = await _lockService.AcquireScopeAsync(connection, dialect, introspector, config, ct);
        }

        try
        {
            IReadOnlyList<RanChangeSet> ranList;
            int nextOrder;
            if (options.DryRunSql)
            {
                var tableExists = await introspector.TableExistsAsync(
                    connection,
                    config.LiquibaseSchemaName ?? config.DefaultSchemaName,
                    config.ChangeLogTableName,
                    ct);
                ranList = tableExists
                    ? await _historyService.GetRanChangeSetsAsync(connection, dialect, config, ct: ct)
                    : [];
                nextOrder = ranList.Count == 0 ? 1 : ranList.Max(r => r.OrderExecuted) + 1;
                WriteScriptHeader(sqlBuilder!, options.SyncOnly ? "Sync Change Log Script" : "Update Database Script", changeLog.FilePath, dialect.Name);
                if (!tableExists)
                {
                    sqlBuilder!.AppendLine("-- Create Database Change Log Table");
                    foreach (var stmt in _historyService.GetCreateTableSql(config, dialect))
                    {
                        sqlBuilder.AppendLine(EnsureSemicolon(stmt.Sql));
                    }

                    sqlBuilder.AppendLine();
                }

                sqlBuilder!.AppendLine("-- Lock Database");
                sqlBuilder.AppendLine(EnsureSemicolon(_lockService.BuildAcquireLockSql(config, dialect).Sql));
                sqlBuilder.AppendLine();
            }
            else
            {
                ranList = await _historyService.GetRanChangeSetsAsync(connection, dialect, config, ct: ct);
                nextOrder = await _historyService.GetNextOrderExecutedAsync(connection, dialect, config, ct: ct);
            }

            var ranByKey = new Dictionary<string, RanChangeSet>(StringComparer.OrdinalIgnoreCase);
            foreach (var ran in ranList)
            {
                ranByKey[ran.Key] = ran;
            }

            // Evaluate changelog-level preconditions
            if (changeLog.Preconditions is not null && changeLog.Preconditions.Preconditions.Count > 0)
            {
                var rootOutcome = await _preconditionEvaluator.EvaluateAsync(
                    changeLog.Preconditions,
                    new PreconditionEvaluationContext
                    {
                        Connection = connection,
                        Dialect = dialect,
                        Introspector = introspector,
                        RanChangeSets = ranList,
                        Config = config,
                        Properties = properties,
                        CustomExtensions = _customExtensions,
                        QuotingStrategy = changeLog.ObjectQuotingStrategy ?? ObjectQuotingStrategy.Legacy,
                        IsSqlOutputMode = options.DryRunSql
                    },
                    ct);

                if (rootOutcome.Warning is not null)
                {
                    warnings.Add(rootOutcome.Warning);
                }

                if (rootOutcome.Disposition != PreconditionDisposition.Proceed)
                {
                    if (sqlBuilder is not null)
                    {
                        sqlBuilder.AppendLine($"-- ChangeLog skipped by precondition: {rootOutcome.Warning}");
                        WriteLockRelease(sqlBuilder, config, dialect);
                    }

                    return (new UpdateResult(true, deploymentId, executed, skipped, sw.ElapsedMilliseconds, warnings), sqlBuilder?.ToString());
                }
            }

            var orderedChangeSets = OrderAndFilterChangeSets(changeLog, config, dialect.Name, options);
            var tagReached = false;

            foreach (var cs in orderedChangeSets)
            {
                ct.ThrowIfCancellationRequested();

                if (options.MaxCount.HasValue && executed.Count + skipped.Count >= options.MaxCount.Value)
                {
                    break;
                }

                if (tagReached)
                {
                    break;
                }

                var checksum = CanonicalChecksumCalculator.ComputeChangeSetChecksum(cs);
                var hasRan = ranByKey.TryGetValue(cs.Key, out var existingRan);
                var isRerun = false;

                if (hasRan && existingRan is not null)
                {
                    if (string.IsNullOrWhiteSpace(existingRan.Md5Sum))
                    {
                        if (!options.DryRunSql)
                        {
                            await _historyService.UpdateChecksumAsync(connection, dialect, config, existingRan, checksum, ct: ct);
                        }

                        existingRan = existingRan with { Md5Sum = checksum };
                        ranByKey[cs.Key] = existingRan;
                    }
                    else if (!ValidCheckSumMatcher.IsValid(checksum, existingRan.Md5Sum, cs.ValidCheckSums))
                    {
                        if (cs.RunOnChange)
                        {
                            isRerun = true;
                        }
                        else if (cs.OnValidationFail == OnValidationFail.MarkRan)
                        {
                            warnings.Add($"Checksum mismatch for '{cs.Key}', marked as MARK_RAN due to onValidationFail=MARK_RAN.");
                            skipped.Add(ToSummary(cs, checksum, ExecType.MarkRan, "Checksum mismatch - marked ran"));
                            continue;
                        }
                        else
                        {
                            throw new ChecksumValidationException(cs.Key, existingRan.Md5Sum, checksum);
                        }
                    }

                    if (!isRerun && !cs.RunAlways)
                    {
                        if (options.ToTag is not null &&
                            string.Equals(ChangeLogHistoryService.ExtractTag(cs), options.ToTag, StringComparison.Ordinal))
                        {
                            tagReached = true;
                        }

                        continue;
                    }

                    if (cs.RunAlways)
                    {
                        isRerun = true;
                    }
                }

                var quotingStrategy = cs.ObjectQuotingStrategy ?? changeLog.ObjectQuotingStrategy ?? ObjectQuotingStrategy.Legacy;
                var execType = ExecType.Executed;

                if (!options.SyncOnly && cs.Preconditions is not null && cs.Preconditions.Preconditions.Count > 0)
                {
                    var preOutcome = await _preconditionEvaluator.EvaluateAsync(
                        cs.Preconditions,
                        new PreconditionEvaluationContext
                        {
                            Connection = connection,
                            Dialect = dialect,
                            Introspector = introspector,
                            RanChangeSets = ranList,
                            Config = config,
                            Properties = properties,
                            CustomExtensions = _customExtensions,
                            QuotingStrategy = quotingStrategy,
                            IsSqlOutputMode = options.DryRunSql
                        },
                        ct);

                    if (preOutcome.Warning is not null)
                    {
                        warnings.Add($"[{cs.Key}] {preOutcome.Warning}");
                    }

                    if (preOutcome.Disposition == PreconditionDisposition.Skip)
                    {
                        skipped.Add(ToSummary(cs, checksum, ExecType.Skipped, preOutcome.Warning));
                        continue;
                    }

                    if (preOutcome.Disposition == PreconditionDisposition.MarkRan)
                    {
                        execType = ExecType.MarkRan;
                    }
                }

                if (execType == ExecType.Executed && isRerun)
                {
                    execType = ExecType.Reran;
                }

                var order = nextOrder++;
                var desc = ChangeLogHistoryService.BuildDescription(cs);
                var tag = ChangeLogHistoryService.ExtractTag(cs);
                var modifyRules = CombineModifySqlRules(changeLog, cs);

                if (options.DryRunSql)
                {
                    sqlBuilder!.AppendLine($"-- Changeset {cs.EffectiveFilePath}::{cs.Id}::{cs.Author}");
                    if (!string.IsNullOrWhiteSpace(cs.Comment))
                    {
                        sqlBuilder.AppendLine($"-- Comment: {cs.Comment}");
                    }

                    if (!options.SyncOnly && execType != ExecType.MarkRan)
                    {
                        var stmts = GenerateChangeSetStatements(cs, dialect, resourceAccessor, csvReader, config, properties, modifyRules, quotingStrategy, warnings, isDryRun: true);
                        foreach (var stmt in stmts)
                        {
                            sqlBuilder.AppendLine(EnsureSemicolon(stmt.Sql));
                        }
                    }

                    var trackingStmt = hasRan
                        ? _historyService.BuildUpdateReranSql(config, dialect, cs, checksum, execType, order, deploymentId, tag)
                        : _historyService.BuildInsertSql(config, dialect, cs, checksum, execType, order, deploymentId, desc, tag);
                    sqlBuilder.AppendLine(EnsureSemicolon(trackingStmt.Sql));
                    sqlBuilder.AppendLine();

                    executed.Add(ToSummary(cs, checksum, execType));
                }
                else
                {
                    var useTx = cs.RunInTransaction && dialect.SupportsDdlTransactions && !options.SyncOnly && execType != ExecType.MarkRan;
                    IDatabaseTransaction? tx = null;
                    try
                    {
                        if (useTx)
                        {
                            tx = await connection.BeginTransactionAsync(ct);
                        }

                        if (!options.SyncOnly && execType != ExecType.MarkRan)
                        {
                            await ExecuteChangeSetChangesAsync(
                                cs, connection, dialect, resourceAccessor, csvReader, config, properties, modifyRules, quotingStrategy, tx, warnings, ct);
                        }

                        await _historyService.RecordExecutedAsync(
                            connection, dialect, config, cs, checksum, execType, order, deploymentId, hasRan, desc, tag, tx, ct);

                        if (tx is not null)
                        {
                            await tx.CommitAsync(ct);
                        }

                        var newRan = new RanChangeSet
                        {
                            Id = cs.Id,
                            Author = cs.Author,
                            FileName = cs.EffectiveFilePath,
                            DateExecuted = DateTimeOffset.UtcNow,
                            OrderExecuted = order,
                            ExecType = execType,
                            Md5Sum = checksum,
                            Description = desc,
                            Comments = cs.Comment,
                            Tag = tag,
                            LiquibaseVersion = ChangeLogHistoryService.LiquibaseVersion,
                            Contexts = cs.Context,
                            Labels = cs.Labels,
                            DeploymentId = deploymentId
                        };
                        ranByKey[cs.Key] = newRan;
                        ranList = [.. ranList, newRan];

                        if (execType == ExecType.MarkRan)
                        {
                            skipped.Add(ToSummary(cs, checksum, execType, "Precondition failed - marked ran"));
                        }
                        else
                        {
                            executed.Add(ToSummary(cs, checksum, execType));
                        }
                    }
                    catch (Exception ex)
                    {
                        if (tx is not null)
                        {
                            try
                            {
                                await tx.RollbackAsync(CancellationToken.None);
                            }
                            catch
                            {
                                // Ignore rollback error to preserve root cause.
                            }
                        }

                        if (!cs.FailOnError)
                        {
                            warnings.Add($"[{cs.Key}] Failed with failOnError=false: {ex.Message}");
                            skipped.Add(ToSummary(cs, checksum, ExecType.Failed, ex.Message));
                        }
                        else if (ex is DotSchemaException)
                        {
                            throw;
                        }
                        else
                        {
                            throw new DatabaseExecutionException(
                                $"Migration failed for changeset '{cs.Key}': {ex.Message}",
                                failedSql: null,
                                changeSetKey: cs.Key,
                                innerException: ex);
                        }
                    }
                    finally
                    {
                        if (tx is not null)
                        {
                            await tx.DisposeAsync();
                        }
                    }
                }

                if (options.ToTag is not null && string.Equals(tag, options.ToTag, StringComparison.Ordinal))
                {
                    tagReached = true;
                }
            }

            if (sqlBuilder is not null)
            {
                WriteLockRelease(sqlBuilder, config, dialect);
            }

            sw.Stop();
            return (new UpdateResult(true, deploymentId, executed, skipped, sw.ElapsedMilliseconds, warnings), sqlBuilder?.ToString());
        }
        finally
        {
            if (lockScope is not null)
            {
                await lockScope.DisposeAsync();
            }
        }
    }

    public IReadOnlyList<ChangeSet> GetPendingChangeSets(
        DatabaseChangeLog changeLog,
        IReadOnlyList<RanChangeSet> ranChangeSets,
        DotSchemaConfiguration config,
        string dialectName,
        ExecutionOptions? options = null)
    {
        var ranByKey = new Dictionary<string, RanChangeSet>(StringComparer.OrdinalIgnoreCase);
        foreach (var ran in ranChangeSets)
        {
            ranByKey[ran.Key] = ran;
        }

        var ordered = OrderAndFilterChangeSets(changeLog, config, dialectName, options);
        var pending = new List<ChangeSet>();
        foreach (var cs in ordered)
        {
            if (ranByKey.TryGetValue(cs.Key, out var existing))
            {
                var checksum = CanonicalChecksumCalculator.ComputeChangeSetChecksum(cs);
                var changed = !string.IsNullOrWhiteSpace(existing.Md5Sum) &&
                              !ValidCheckSumMatcher.IsValid(checksum, existing.Md5Sum, cs.ValidCheckSums);
                if (cs.RunAlways || (cs.RunOnChange && changed))
                {
                    pending.Add(cs);
                }
            }
            else
            {
                pending.Add(cs);
            }

            if (options?.MaxCount.HasValue == true && pending.Count >= options.MaxCount.Value)
            {
                break;
            }

            if (options?.ToTag is not null && string.Equals(ChangeLogHistoryService.ExtractTag(cs), options.ToTag, StringComparison.Ordinal))
            {
                break;
            }
        }

        return pending;
    }

    internal IReadOnlyList<SqlStatement> GenerateStatementsForChange(
        ChangeBase change,
        ChangeSet changeSet,
        IDatabaseDialect dialect,
        IResourceAccessor resourceAccessor,
        ICsvReader csvReader,
        DotSchemaConfiguration config,
        PropertySubstitutor properties,
        IReadOnlyList<ModifySqlRule> modifyRules,
        ObjectQuotingStrategy quotingStrategy,
        List<string> warnings,
        bool isRollback,
        bool isDryRun)
    {
        var context = new SqlGenerationContext
        {
            QuotingStrategy = quotingStrategy,
            DefaultSchemaName = config.DefaultSchemaName,
            DefaultCatalogName = config.DefaultCatalogName,
            ResourceAccessor = resourceAccessor,
            CsvReader = csvReader,
            ChangeLogPhysicalFilePath = changeSet.PhysicalFilePath ?? changeSet.FilePath,
            // Engine applies modifySql once after generating statements (including sql/sqlFile/loadData/custom).
            // Leave null here so dialects do not double-apply prepend/append rules.
            ModifySqlRules = null,
            RuntimeContexts = string.IsNullOrWhiteSpace(config.Contexts)
                ? null
                : BooleanExpressionEvaluator.ParseTermList(config.Contexts),
            RuntimeLabelFilter = config.LabelFilter,
            IsRollback = isRollback,
            CustomExtensions = _customExtensions
        };

        IReadOnlyList<SqlStatement> raw;
        switch (change)
        {
            case EmptyChange:
            case TagDatabaseChange:
                return [];

            case OutputChange output:
                var msg = properties.SubstituteRequired(output.Message);
                warnings.Add($"OUTPUT: {msg}");
                return isDryRun ? [new SqlStatement($"-- OUTPUT: {msg}")] : [];

            case StopChange stop:
                if (isDryRun)
                {
                    return [new SqlStatement($"-- STOP: {stop.Message ?? "Migration stopped"}")];
                }

                throw new DotSchemaException(stop.Message ?? $"Stop change triggered in changeset '{changeSet.Key}'.");

            case ExecuteCommandChange exec:
                if (!isDryRun)
                {
                    ExecuteOsCommand(exec, properties, warnings);
                }

                return isDryRun ? [new SqlStatement($"-- EXECUTE COMMAND: {exec.Executable} {string.Join(' ', exec.Args)}")] : [];

            case SqlChange sqlChange:
                if (!DbmsMatcher.Matches(sqlChange.Dbms, dialect.Name))
                {
                    return [];
                }

                var resolvedSql = properties.SubstituteRequired(sqlChange.Sql);
                raw = SqlSplitter.Split(resolvedSql, sqlChange.SplitStatements, sqlChange.StripComments, sqlChange.EndDelimiter)
                    .Select(s => new SqlStatement(s))
                    .ToList();
                break;

            case SqlFileChange sqlFile:
                if (!DbmsMatcher.Matches(sqlFile.Dbms, dialect.Name))
                {
                    return [];
                }

                var resolvedPath = ResolveAssetPath(resourceAccessor, changeSet, sqlFile.Path, sqlFile.RelativeToChangelogFile);
                if (!resourceAccessor.Exists(resolvedPath))
                {
                    throw new DotSchemaException($"SQL file '{resolvedPath}' referenced by changeset '{changeSet.Key}' was not found.");
                }

                var encoding = string.IsNullOrWhiteSpace(sqlFile.Encoding) ? null : Encoding.GetEncoding(sqlFile.Encoding);
                var fileContent = properties.SubstituteRequired(resourceAccessor.ReadAllText(resolvedPath, encoding));
                raw = SqlSplitter.Split(fileContent, sqlFile.SplitStatements, sqlFile.StripComments, sqlFile.EndDelimiter)
                    .Select(s => new SqlStatement(s))
                    .ToList();
                break;

            case LoadUpdateDataChange loadUpdate:
                raw = GenerateLoadDataStatements(loadUpdate, changeSet, dialect, resourceAccessor, csvReader, config, quotingStrategy, isUpdate: true);
                break;

            case LoadDataChange loadData:
                raw = GenerateLoadDataStatements(loadData, changeSet, dialect, resourceAccessor, csvReader, config, quotingStrategy, isUpdate: false);
                break;

            case CustomChange custom:
                if (_customExtensions is null || !_customExtensions.TryGetChange(custom.ClassName, out var customImpl) || customImpl is null)
                {
                    throw new ConfigurationException($"Custom change '{custom.ClassName}' is not registered in CustomExtensionRegistry.");
                }

                var resolvedParams = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (var kvp in custom.Params)
                {
                    resolvedParams[kvp.Key] = properties.SubstituteRequired(kvp.Value);
                }

                if (isRollback)
                {
                    raw = customImpl.GenerateRollbackStatements(resolvedParams, dialect, context)
                        ?? throw new RollbackImpossibleException(changeSet.Key, $"Custom change '{custom.ClassName}' does not provide rollback statements.");
                }
                else
                {
                    raw = customImpl.GenerateStatements(resolvedParams, dialect, context);
                }

                break;

            default:
                raw = dialect.GenerateSql(change, context);
                break;
        }

        if (modifyRules.Count == 0 || raw.Count == 0)
        {
            return raw;
        }

        return ModifySqlApplier.Apply(
            raw,
            modifyRules,
            dialect.Name,
            context.RuntimeContexts,
            context.RuntimeLabelFilter,
            isRollback);
    }

    private IReadOnlyList<SqlStatement> GenerateChangeSetStatements(
        ChangeSet cs,
        IDatabaseDialect dialect,
        IResourceAccessor resourceAccessor,
        ICsvReader csvReader,
        DotSchemaConfiguration config,
        PropertySubstitutor properties,
        IReadOnlyList<ModifySqlRule> modifyRules,
        ObjectQuotingStrategy quotingStrategy,
        List<string> warnings,
        bool isDryRun)
    {
        var all = new List<SqlStatement>();
        foreach (var change in cs.Changes)
        {
            all.AddRange(GenerateStatementsForChange(
                change, cs, dialect, resourceAccessor, csvReader, config, properties, modifyRules, quotingStrategy, warnings, isRollback: false, isDryRun));
        }

        return all;
    }

    private async Task ExecuteChangeSetChangesAsync(
        ChangeSet cs,
        IDatabaseConnection connection,
        IDatabaseDialect dialect,
        IResourceAccessor resourceAccessor,
        ICsvReader csvReader,
        DotSchemaConfiguration config,
        PropertySubstitutor properties,
        IReadOnlyList<ModifySqlRule> modifyRules,
        ObjectQuotingStrategy quotingStrategy,
        IDatabaseTransaction? tx,
        List<string> warnings,
        CancellationToken ct)
    {
        foreach (var change in cs.Changes)
        {
            ct.ThrowIfCancellationRequested();

            // Special runtime upsert handling for loadUpdateData so it works consistently across all dialects & fakes
            if (change is LoadUpdateDataChange loadUpdate)
            {
                await ExecuteLoadUpdateDataAsync(loadUpdate, cs, connection, dialect, resourceAccessor, csvReader, config, modifyRules, quotingStrategy, tx, ct);
                continue;
            }

            var stmts = GenerateStatementsForChange(
                change, cs, dialect, resourceAccessor, csvReader, config, properties, modifyRules, quotingStrategy, warnings, isRollback: false, isDryRun: false);

            foreach (var stmt in stmts)
            {
                try
                {
                    await connection.ExecuteNonQueryAsync(stmt.Sql, stmt.Parameters, tx, ct);
                }
                catch (Exception ex) when (ex is not DotSchemaException)
                {
                    throw new DatabaseExecutionException(
                        $"SQL execution failed in changeset '{cs.Key}': {ex.Message}",
                        stmt.Sql,
                        cs.Key,
                        ex);
                }
            }
        }
    }

    private static IReadOnlyList<SqlStatement> GenerateLoadDataStatements(
        LoadDataChange loadData,
        ChangeSet changeSet,
        IDatabaseDialect dialect,
        IResourceAccessor resourceAccessor,
        ICsvReader csvReader,
        DotSchemaConfiguration config,
        ObjectQuotingStrategy quotingStrategy,
        bool isUpdate)
    {
        var csvPath = ResolveAssetPath(resourceAccessor, changeSet, loadData.File, loadData.RelativeToChangelogFile);
        if (!resourceAccessor.Exists(csvPath))
        {
            throw new DotSchemaException($"CSV file '{csvPath}' referenced by changeset '{changeSet.Key}' was not found.");
        }

        var encoding = string.IsNullOrWhiteSpace(loadData.Encoding) ? null : Encoding.GetEncoding(loadData.Encoding);
        var content = resourceAccessor.ReadAllText(csvPath, encoding);
        var sep = string.IsNullOrEmpty(loadData.Separator) ? ',' : loadData.Separator[0];
        var quote = string.IsNullOrEmpty(loadData.QuoteChar) ? '"' : loadData.QuoteChar[0];
        var csv = csvReader.Read(content, sep, quote, loadData.CommentLineStartsWith);
        if (csv.Rows.Count == 0)
        {
            return [];
        }

        var table = dialect.FormatTableName(
            loadData.CatalogName ?? config.DefaultCatalogName,
            loadData.SchemaName ?? config.DefaultSchemaName,
            loadData.TableName,
            quotingStrategy);

        var statements = new List<SqlStatement>(csv.Rows.Count);
        var pkCols = isUpdate && loadData is LoadUpdateDataChange lu
            ? lu.PrimaryKey.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            : [];
        var onlyUpdate = isUpdate && loadData is LoadUpdateDataChange luOnly && luOnly.OnlyUpdate;

        foreach (var row in csv.Rows)
        {
            var mapped = MapCsvRow(csv.Headers, row, loadData.Columns);
            if (mapped.Count == 0)
            {
                continue;
            }

            if (isUpdate && pkCols.Length > 0)
            {
                var pkSet = new HashSet<string>(pkCols, StringComparer.OrdinalIgnoreCase);
                var setParts = mapped
                    .Where(m => !pkSet.Contains(m.ColumnName) && m.AllowUpdate)
                    .Select(m => $"{dialect.QuoteIdentifier(m.ColumnName, quotingStrategy)} = {FormatCoercedValue(dialect, m.Value, m.ColumnType)}")
                    .ToList();
                var whereParts = mapped
                    .Where(m => pkSet.Contains(m.ColumnName))
                    .Select(m => $"{dialect.QuoteIdentifier(m.ColumnName, quotingStrategy)} = {FormatCoercedValue(dialect, m.Value, m.ColumnType)}")
                    .ToList();

                if (setParts.Count > 0 && whereParts.Count > 0)
                {
                    statements.Add(new SqlStatement($"UPDATE {table} SET {string.Join(", ", setParts)} WHERE {string.Join(" AND ", whereParts)}"));
                }

                if (!onlyUpdate)
                {
                    var colsSql = string.Join(", ", mapped.Select(m => dialect.QuoteIdentifier(m.ColumnName, quotingStrategy)));
                    var valsSql = string.Join(", ", mapped.Select(m => FormatCoercedValue(dialect, m.Value, m.ColumnType)));
                    statements.Add(new SqlStatement($"INSERT INTO {table} ({colsSql}) VALUES ({valsSql})"));
                }
            }
            else
            {
                var colsSql = string.Join(", ", mapped.Select(m => dialect.QuoteIdentifier(m.ColumnName, quotingStrategy)));
                var valsSql = string.Join(", ", mapped.Select(m => FormatCoercedValue(dialect, m.Value, m.ColumnType)));
                statements.Add(new SqlStatement($"INSERT INTO {table} ({colsSql}) VALUES ({valsSql})"));
            }
        }

        return statements;
    }

    private static async Task ExecuteLoadUpdateDataAsync(
        LoadUpdateDataChange loadUpdate,
        ChangeSet changeSet,
        IDatabaseConnection connection,
        IDatabaseDialect dialect,
        IResourceAccessor resourceAccessor,
        ICsvReader csvReader,
        DotSchemaConfiguration config,
        IReadOnlyList<ModifySqlRule> modifyRules,
        ObjectQuotingStrategy quotingStrategy,
        IDatabaseTransaction? tx,
        CancellationToken ct)
    {
        var csvPath = ResolveAssetPath(resourceAccessor, changeSet, loadUpdate.File, loadUpdate.RelativeToChangelogFile);
        if (!resourceAccessor.Exists(csvPath))
        {
            throw new DotSchemaException($"CSV file '{csvPath}' referenced by changeset '{changeSet.Key}' was not found.");
        }

        var encoding = string.IsNullOrWhiteSpace(loadUpdate.Encoding) ? null : Encoding.GetEncoding(loadUpdate.Encoding);
        var content = resourceAccessor.ReadAllText(csvPath, encoding);
        var sep = string.IsNullOrEmpty(loadUpdate.Separator) ? ',' : loadUpdate.Separator[0];
        var quote = string.IsNullOrEmpty(loadUpdate.QuoteChar) ? '"' : loadUpdate.QuoteChar[0];
        var csv = csvReader.Read(content, sep, quote, loadUpdate.CommentLineStartsWith);
        if (csv.Rows.Count == 0)
        {
            return;
        }

        var table = dialect.FormatTableName(
            loadUpdate.CatalogName ?? config.DefaultCatalogName,
            loadUpdate.SchemaName ?? config.DefaultSchemaName,
            loadUpdate.TableName,
            quotingStrategy);
        var pkCols = loadUpdate.PrimaryKey.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var pkSet = new HashSet<string>(pkCols, StringComparer.OrdinalIgnoreCase);
        var runtimeContexts = string.IsNullOrWhiteSpace(config.Contexts)
            ? null
            : BooleanExpressionEvaluator.ParseTermList(config.Contexts);

        foreach (var row in csv.Rows)
        {
            var mapped = MapCsvRow(csv.Headers, row, loadUpdate.Columns);
            if (mapped.Count == 0)
            {
                continue;
            }

            var whereParts = mapped
                .Where(m => pkSet.Contains(m.ColumnName))
                .Select(m => $"{dialect.QuoteIdentifier(m.ColumnName, quotingStrategy)} = {FormatCoercedValue(dialect, m.Value, m.ColumnType)}")
                .ToList();

            var exists = false;
            if (whereParts.Count > 0)
            {
                var countSql = $"SELECT COUNT(*) FROM {table} WHERE {string.Join(" AND ", whereParts)}";
                var rawCount = await connection.ExecuteScalarAsync(countSql, transaction: tx, ct: ct);
                exists = Convert.ToInt64(rawCount ?? 0, CultureInfo.InvariantCulture) > 0;
            }

            string sql;
            if (exists)
            {
                var setParts = mapped
                    .Where(m => !pkSet.Contains(m.ColumnName) && m.AllowUpdate)
                    .Select(m => $"{dialect.QuoteIdentifier(m.ColumnName, quotingStrategy)} = {FormatCoercedValue(dialect, m.Value, m.ColumnType)}")
                    .ToList();
                if (setParts.Count == 0)
                {
                    continue;
                }

                sql = $"UPDATE {table} SET {string.Join(", ", setParts)} WHERE {string.Join(" AND ", whereParts)}";
            }
            else if (!loadUpdate.OnlyUpdate)
            {
                var colsSql = string.Join(", ", mapped.Select(m => dialect.QuoteIdentifier(m.ColumnName, quotingStrategy)));
                var valsSql = string.Join(", ", mapped.Select(m => FormatCoercedValue(dialect, m.Value, m.ColumnType)));
                sql = $"INSERT INTO {table} ({colsSql}) VALUES ({valsSql})";
            }
            else
            {
                continue;
            }

            sql = ModifySqlApplier.Apply(sql, modifyRules, dialect.Name, runtimeContexts, config.LabelFilter, isRollback: false);
            await connection.ExecuteNonQueryAsync(sql, transaction: tx, ct: ct);
        }
    }

    private sealed record MappedCsvCell(string ColumnName, object? Value, LoadDataColumnType? ColumnType, bool AllowUpdate);

    private static List<MappedCsvCell> MapCsvRow(
        IReadOnlyList<string> headers,
        IReadOnlyList<string?> row,
        IReadOnlyList<LoadDataColumnConfig> configs)
    {
        var result = new List<MappedCsvCell>(headers.Count);

        for (var i = 0; i < headers.Count; i++)
        {
            var header = headers[i];
            var cfg = configs.FirstOrDefault(c =>
                (c.Index.HasValue && c.Index.Value == i) ||
                (!string.IsNullOrWhiteSpace(c.Header) && string.Equals(c.Header, header, StringComparison.OrdinalIgnoreCase)) ||
                (!string.IsNullOrWhiteSpace(c.Name) && string.Equals(c.Name, header, StringComparison.OrdinalIgnoreCase)));

            if (cfg?.Type == LoadDataColumnType.Skip)
            {
                continue;
            }

            var columnName = !string.IsNullOrWhiteSpace(cfg?.Name) ? cfg.Name : header;
            var rawVal = i < row.Count ? row[i] : null;
            if (cfg?.NullPlaceholder is not null && string.Equals(rawVal, cfg.NullPlaceholder, StringComparison.Ordinal))
            {
                rawVal = null;
            }

            if (string.IsNullOrEmpty(rawVal) && cfg is not null)
            {
                rawVal = cfg.DefaultValue ?? cfg.DefaultValueNumeric ?? cfg.DefaultValueDate ?? cfg.DefaultValueComputed
                    ?? (cfg.DefaultValueBoolean.HasValue ? (cfg.DefaultValueBoolean.Value ? "true" : "false") : null);
            }

            var coerced = CoerceValue(rawVal, cfg?.Type);
            result.Add(new MappedCsvCell(columnName, coerced, cfg?.Type, cfg?.AllowUpdate ?? true));
        }

        return result;
    }

    private static object? CoerceValue(string? raw, LoadDataColumnType? type)
    {
        if (raw is null)
        {
            return null;
        }

        if (raw.Equals("NULL", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        return type switch
        {
            LoadDataColumnType.Numeric =>
                decimal.TryParse(raw, NumberStyles.Any, CultureInfo.InvariantCulture, out var num) ? num : raw,
            LoadDataColumnType.Boolean =>
                raw.Equals("true", StringComparison.OrdinalIgnoreCase) || raw == "1" || raw.Equals("yes", StringComparison.OrdinalIgnoreCase),
            LoadDataColumnType.Uuid =>
                Guid.TryParse(raw, out var g) ? g.ToString() : raw,
            _ => raw
        };
    }

    private static string FormatCoercedValue(IDatabaseDialect dialect, object? value, LoadDataColumnType? type)
    {
        if (value is null)
        {
            return "NULL";
        }

        if (type is LoadDataColumnType.Computed or LoadDataColumnType.Sequence)
        {
            return Convert.ToString(value, CultureInfo.InvariantCulture) ?? "NULL";
        }

        return dialect.FormatLiteral(value, type);
    }

    private static void ExecuteOsCommand(ExecuteCommandChange cmd, PropertySubstitutor properties, List<string> warnings)
    {
        if (!string.IsNullOrWhiteSpace(cmd.Os) && !MatchesCurrentOs(cmd.Os))
        {
            warnings.Add($"Skipping executeCommand '{cmd.Executable}' because OS filter '{cmd.Os}' does not match current OS.");
            return;
        }

        var psi = new ProcessStartInfo
        {
            FileName = properties.SubstituteRequired(cmd.Executable),
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };

        foreach (var arg in cmd.Args)
        {
            psi.ArgumentList.Add(properties.SubstituteRequired(arg));
        }

        var timeoutMs = ParseTimeoutMs(cmd.Timeout);
        using var process = Process.Start(psi)
            ?? throw new DotSchemaException($"Failed to start command '{cmd.Executable}'.");

        var finished = process.WaitForExit(timeoutMs);
        if (!finished)
        {
            try
            {
                process.Kill(entireProcessTree: true);
            }
            catch
            {
                // Ignore kill errors.
            }

            throw new DotSchemaException($"Command '{cmd.Executable}' timed out after {timeoutMs}ms.");
        }

        var stdout = process.StandardOutput.ReadToEnd().Trim();
        var stderr = process.StandardError.ReadToEnd().Trim();
        if (!string.IsNullOrEmpty(stdout))
        {
            warnings.Add($"CMD[{cmd.Executable}]: {stdout}");
        }

        if (process.ExitCode != 0)
        {
            throw new DotSchemaException($"Command '{cmd.Executable}' exited with code {process.ExitCode}: {stderr}");
        }
    }

    private static bool MatchesCurrentOs(string osFilter)
    {
        var current = OperatingSystem.IsWindows() ? "windows"
            : OperatingSystem.IsMacOS() ? "mac"
            : OperatingSystem.IsLinux() ? "linux"
            : "other";

        foreach (var part in osFilter.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var norm = part.ToLowerInvariant();
            if (norm == "all" || norm == current || (norm == "macos" && current == "mac") || (norm == "unix" && current is "linux" or "mac"))
            {
                return true;
            }
        }

        return false;
    }

    private static int ParseTimeoutMs(string? timeout)
    {
        if (string.IsNullOrWhiteSpace(timeout))
        {
            return 60_000;
        }

        var trimmed = timeout.Trim().ToLowerInvariant();
        if (trimmed.EndsWith("ms", StringComparison.Ordinal) && int.TryParse(trimmed[..^2], out var ms))
        {
            return ms;
        }

        if (trimmed.EndsWith('s') && int.TryParse(trimmed[..^1], out var sec))
        {
            return sec * 1000;
        }

        if (trimmed.EndsWith('m') && int.TryParse(trimmed[..^1], out var min))
        {
            return min * 60_000;
        }

        return int.TryParse(trimmed, out var raw) ? raw : 60_000;
    }

    internal static string ResolveAssetPath(IResourceAccessor resourceAccessor, ChangeSet changeSet, string path, bool relativeToChangelogFile)
    {
        if (!relativeToChangelogFile)
        {
            return path;
        }

        var baseFile = changeSet.PhysicalFilePath ?? changeSet.FilePath;
        return string.IsNullOrWhiteSpace(baseFile)
            ? path
            : resourceAccessor.ResolveRelativePath(baseFile, path);
    }

    internal static void WriteScriptHeader(StringBuilder sb, string title, string? changeLogPath, string dialectName)
    {
        sb.AppendLine("-- *********************************************************************");
        sb.AppendLine($"-- {title}");
        sb.AppendLine("-- *********************************************************************");
        if (!string.IsNullOrWhiteSpace(changeLogPath))
        {
            sb.AppendLine($"-- Change Log: {changeLogPath}");
        }

        sb.AppendLine($"-- Ran at: {DateTimeOffset.UtcNow.ToString("u", CultureInfo.InvariantCulture)}");
        sb.AppendLine($"-- Database: {dialectName}");
        sb.AppendLine($"-- DotSchema (Liquibase {ChangeLogHistoryService.LiquibaseVersion} compatible)");
        sb.AppendLine("-- *********************************************************************");
        sb.AppendLine();
    }

    internal void WriteLockRelease(StringBuilder sb, DotSchemaConfiguration config, IDatabaseDialect dialect)
    {
        sb.AppendLine("-- Release Database Lock");
        sb.AppendLine(EnsureSemicolon(_lockService.BuildReleaseLockSql(config, dialect).Sql));
    }

    internal static string EnsureSemicolon(string sql)
    {
        var trimmed = sql.TrimEnd();
        if (trimmed.Length == 0 || trimmed.StartsWith("--", StringComparison.Ordinal) && !trimmed.Contains('\n'))
        {
            return trimmed;
        }

        return trimmed.EndsWith(';') ? trimmed : trimmed + ";";
    }

    internal static ChangeSetSummary ToSummary(ChangeSet cs, string? checksum, ExecType? execType = null, string? message = null) =>
        new(cs.Id, cs.Author, cs.EffectiveFilePath, ChangeLogHistoryService.BuildDescription(cs), checksum, execType, message);

    internal static ChangeSetSummary ToSummary(RanChangeSet ran, ExecType? execType = null, string? message = null) =>
        new(ran.Id, ran.Author, ran.FileName, ran.Description, ran.Md5Sum, execType ?? ran.ExecType, message);
}
