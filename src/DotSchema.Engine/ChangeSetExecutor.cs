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

        if (first.Count == 0 && last.Count == 0)
        {
            return normal;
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
        var runtimeContexts = string.IsNullOrWhiteSpace(config.Contexts)
            ? null
            : BooleanExpressionEvaluator.ParseTermList(config.Contexts);
        var coalesceTx = !options.DryRunSql && dialect.SupportsSavepoints && dialect.SupportsDdlTransactions;

        LockService.LockScope? lockScope = null;
        if (!options.DryRunSql)
        {
            await _historyService.EnsureTableExistsAsync(connection, dialect, introspector, config, ct);
            lockScope = await _lockService.AcquireScopeAsync(connection, dialect, introspector, config, ct);
        }

        IDatabaseTransaction? outerTx = null;
        var outerTxPoisoned = false;
        var savepointIndex = 0;

        async Task FlushOuterTxAsync(CancellationToken flushCt)
        {
            if (outerTx is null)
            {
                return;
            }

            var txToClose = outerTx;
            outerTx = null;
            try
            {
                if (!outerTxPoisoned)
                {
                    await txToClose.CommitAsync(flushCt);
                }
                else
                {
                    await txToClose.RollbackAsync(CancellationToken.None);
                }
            }
            catch
            {
                outerTxPoisoned = true;
                throw;
            }
            finally
            {
                outerTxPoisoned = false;
                await txToClose.DisposeAsync();
            }
        }

        try
        {
            List<RanChangeSet> ranList;
            if (options.DryRunSql)
            {
                var tableExists = await introspector.TableExistsAsync(
                    connection,
                    config.LiquibaseSchemaName ?? config.DefaultSchemaName,
                    config.ChangeLogTableName,
                    ct);
                if (tableExists)
                {
                    var fetched = await _historyService.GetRanChangeSetsAsync(connection, dialect, config, ct: ct);
                    ranList = fetched is List<RanChangeSet> existingList ? existingList : [.. fetched];
                }
                else
                {
                    ranList = [];
                }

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
                var fetched = await _historyService.GetRanChangeSetsAsync(connection, dialect, config, ct: ct);
                ranList = fetched is List<RanChangeSet> existingList ? existingList : [.. fetched];
            }

            var maxOrder = 0;
            var ranByKey = new Dictionary<string, RanChangeSet>(ranList.Count, StringComparer.OrdinalIgnoreCase);
            for (var i = 0; i < ranList.Count; i++)
            {
                var ran = ranList[i];
                ranByKey[ran.Key] = ran;
                if (ran.OrderExecuted > maxOrder)
                {
                    maxOrder = ran.OrderExecuted;
                }
            }

            var nextOrder = maxOrder + 1;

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
                        RanChangeSetsByKey = ranByKey,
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
                            try
                            {
                                await _historyService.UpdateChecksumAsync(connection, dialect, config, existingRan, checksum, outerTx, ct);
                            }
                            catch
                            {
                                if (outerTx is not null)
                                {
                                    outerTxPoisoned = true;
                                }

                                throw;
                            }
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
                    // Precondition evaluation queries the connection without a transaction argument;
                    // flush any open coalesced transaction first so ADO.NET sees committed state.
                    if (outerTx is not null)
                    {
                        await FlushOuterTxAsync(ct);
                    }

                    var preOutcome = await _preconditionEvaluator.EvaluateAsync(
                        cs.Preconditions,
                        new PreconditionEvaluationContext
                        {
                            Connection = connection,
                            Dialect = dialect,
                            Introspector = introspector,
                            RanChangeSets = ranList,
                            RanChangeSetsByKey = ranByKey,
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
                        var stmts = GenerateChangeSetStatements(cs, dialect, resourceAccessor, csvReader, config, properties, modifyRules, quotingStrategy, warnings, isDryRun: true, runtimeContexts);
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
                else if (coalesceTx)
                {
                    if (!cs.RunInTransaction)
                    {
                        await FlushOuterTxAsync(ct);

                        try
                        {
                            if (!options.SyncOnly && execType != ExecType.MarkRan)
                            {
                                await ExecuteChangeSetChangesAsync(
                                    cs, connection, dialect, resourceAccessor, csvReader, config, properties, modifyRules, quotingStrategy, tx: null, warnings, runtimeContexts, ct);
                            }

                            await _historyService.RecordExecutedAsync(
                                connection, dialect, config, cs, checksum, execType, order, deploymentId, hasRan, desc, tag, transaction: null, ct);

                            RecordInMemory(ranByKey, ranList, cs, checksum, execType, order, desc, tag, deploymentId, executed, skipped);
                        }
                        catch (Exception ex)
                        {
                            HandleChangeSetException(cs, checksum, ex, warnings, skipped);
                        }
                    }
                    else
                    {
                        var spName = $"dotschema_cs_{savepointIndex++}";
                        var saveSql = dialect.GenerateSavepointSql(spName);
                        var releaseSql = dialect.GenerateReleaseSavepointSql(spName);
                        var rollbackSql = dialect.GenerateRollbackToSavepointSql(spName);
                        var hasSaveSql = !string.IsNullOrWhiteSpace(saveSql);
                        var hasReleaseSql = !string.IsNullOrWhiteSpace(releaseSql);
                        var hasRollbackSql = !string.IsNullOrWhiteSpace(rollbackSql);
                        var hasChanges = !options.SyncOnly && execType != ExecType.MarkRan;
                        var hasLoadUpdate = hasChanges && ContainsLoadUpdateData(cs.Changes);
                        var trackingStmt = hasRan
                            ? _historyService.BuildUpdateReranSql(config, dialect, cs, checksum, execType, order, deploymentId, tag)
                            : _historyService.BuildInsertSql(config, dialect, cs, checksum, execType, order, deploymentId, desc, tag);

                        List<SqlStatement>? batched = null;
                        if (!hasLoadUpdate)
                        {
                            var changeStmts = hasChanges
                                ? GenerateChangeSetStatements(cs, dialect, resourceAccessor, csvReader, config, properties, modifyRules, quotingStrategy, warnings, isDryRun: false, runtimeContexts)
                                : [];
                            var capacity = changeStmts.Count + 1 + (hasSaveSql ? 1 : 0) + (hasReleaseSql ? 1 : 0);
                            batched = new List<SqlStatement>(capacity);
                            if (hasSaveSql)
                            {
                                batched.Add(new SqlStatement(saveSql));
                            }

                            batched.AddRange(changeStmts);
                            batched.Add(trackingStmt);
                            if (hasReleaseSql)
                            {
                                batched.Add(new SqlStatement(releaseSql));
                            }
                        }

                        outerTx ??= await connection.BeginTransactionAsync(ct);

                        var savepointRolledBack = false;
                        try
                        {
                            if (batched is not null)
                            {
                                await connection.ExecuteBatchNonQueryAsync(batched, outerTx, ct);
                            }
                            else
                            {
                                if (hasSaveSql)
                                {
                                    await connection.ExecuteNonQueryAsync(saveSql, transaction: outerTx, ct: ct);
                                }

                                await ExecuteChangeSetChangesAsync(
                                    cs, connection, dialect, resourceAccessor, csvReader, config, properties, modifyRules, quotingStrategy, outerTx, warnings, runtimeContexts, ct);

                                await connection.ExecuteNonQueryAsync(trackingStmt.Sql, trackingStmt.Parameters, outerTx, ct);

                                if (hasReleaseSql)
                                {
                                    await connection.ExecuteNonQueryAsync(releaseSql, transaction: outerTx, ct: ct);
                                }
                            }

                            RecordInMemory(ranByKey, ranList, cs, checksum, execType, order, desc, tag, deploymentId, executed, skipped);
                        }
                        catch (Exception ex)
                        {
                            if (hasRollbackSql)
                            {
                                try
                                {
                                    await connection.ExecuteNonQueryAsync(rollbackSql, transaction: outerTx, ct: CancellationToken.None);
                                    if (hasReleaseSql)
                                    {
                                        await connection.ExecuteNonQueryAsync(releaseSql, transaction: outerTx, ct: CancellationToken.None);
                                    }

                                    savepointRolledBack = true;
                                }
                                catch
                                {
                                    savepointRolledBack = false;
                                }
                            }

                            if (!savepointRolledBack)
                            {
                                outerTxPoisoned = true;
                                await FlushOuterTxAsync(CancellationToken.None);
                            }
                            else if (cs.FailOnError)
                            {
                                // Commit outer transaction so previously succeeded changesets stay durable
                                // while the failed changeset was rolled back to its savepoint.
                                await FlushOuterTxAsync(CancellationToken.None);
                            }

                            HandleChangeSetException(cs, checksum, ex, warnings, skipped);
                        }
                    }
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
                                cs, connection, dialect, resourceAccessor, csvReader, config, properties, modifyRules, quotingStrategy, tx, warnings, runtimeContexts, ct);
                        }

                        await _historyService.RecordExecutedAsync(
                            connection, dialect, config, cs, checksum, execType, order, deploymentId, hasRan, desc, tag, tx, ct);

                        if (tx is not null)
                        {
                            await tx.CommitAsync(ct);
                        }

                        RecordInMemory(ranByKey, ranList, cs, checksum, execType, order, desc, tag, deploymentId, executed, skipped);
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

                        HandleChangeSetException(cs, checksum, ex, warnings, skipped);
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

            if (outerTx is not null)
            {
                await FlushOuterTxAsync(ct);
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
            if (outerTx is not null)
            {
                try
                {
                    await FlushOuterTxAsync(CancellationToken.None);
                }
                catch
                {
                    // Preserve original exception if unwinding.
                }
            }

            if (lockScope is not null)
            {
                await lockScope.DisposeAsync();
            }
        }
    }

    private static bool ContainsLoadUpdateData(IReadOnlyList<ChangeBase> changes)
    {
        for (var i = 0; i < changes.Count; i++)
        {
            if (changes[i] is LoadUpdateDataChange)
            {
                return true;
            }
        }

        return false;
    }

    private static void RecordInMemory(
        Dictionary<string, RanChangeSet> ranByKey,
        List<RanChangeSet> ranList,
        ChangeSet cs,
        string checksum,
        ExecType execType,
        int order,
        string desc,
        string? tag,
        string deploymentId,
        List<ChangeSetSummary> executed,
        List<ChangeSetSummary> skipped)
    {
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
        ranList.Add(newRan);

        if (execType == ExecType.MarkRan)
        {
            skipped.Add(ToSummary(cs, checksum, execType, "Precondition failed - marked ran"));
        }
        else
        {
            executed.Add(ToSummary(cs, checksum, execType));
        }
    }

    private static void HandleChangeSetException(
        ChangeSet cs,
        string checksum,
        Exception ex,
        List<string> warnings,
        List<ChangeSetSummary> skipped)
    {
        if (!cs.FailOnError)
        {
            warnings.Add($"[{cs.Key}] Failed with failOnError=false: {ex.Message}");
            skipped.Add(ToSummary(cs, checksum, ExecType.Failed, ex.Message));
        }
        else if (ex is DotSchemaException)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(ex).Throw();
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
        bool isDryRun,
        IEnumerable<string>? preParsedContexts = null)
    {
        var effectiveContexts = preParsedContexts ?? (string.IsNullOrWhiteSpace(config.Contexts)
            ? null
            : BooleanExpressionEvaluator.ParseTermList(config.Contexts));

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
            RuntimeContexts = effectiveContexts,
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
                raw = GenerateLoadDataStatements(loadUpdate, changeSet, dialect, resourceAccessor, csvReader, config, quotingStrategy, isUpdate: true, allowMultiRowBatch: false);
                break;

            case LoadDataChange loadData:
                raw = GenerateLoadDataStatements(loadData, changeSet, dialect, resourceAccessor, csvReader, config, quotingStrategy, isUpdate: false, allowMultiRowBatch: !isDryRun && modifyRules.Count == 0 && dialect.MaxBatchInsertRows > 1);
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
        bool isDryRun,
        IEnumerable<string>? preParsedContexts)
    {
        if (cs.Changes.Count == 1)
        {
            return GenerateStatementsForChange(
                cs.Changes[0], cs, dialect, resourceAccessor, csvReader, config, properties, modifyRules, quotingStrategy, warnings, isRollback: false, isDryRun, preParsedContexts);
        }

        var all = new List<SqlStatement>(cs.Changes.Count);
        for (var i = 0; i < cs.Changes.Count; i++)
        {
            var generated = GenerateStatementsForChange(
                cs.Changes[i], cs, dialect, resourceAccessor, csvReader, config, properties, modifyRules, quotingStrategy, warnings, isRollback: false, isDryRun, preParsedContexts);
            if (generated.Count > 0)
            {
                all.AddRange(generated);
            }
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
        IEnumerable<string>? preParsedContexts,
        CancellationToken ct)
    {
        for (var i = 0; i < cs.Changes.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var change = cs.Changes[i];

            // Special runtime upsert handling for loadUpdateData so it works consistently across all dialects & fakes
            if (change is LoadUpdateDataChange loadUpdate)
            {
                await ExecuteLoadUpdateDataAsync(loadUpdate, cs, connection, dialect, resourceAccessor, csvReader, config, modifyRules, quotingStrategy, tx, preParsedContexts, ct);
                continue;
            }

            var stmts = GenerateStatementsForChange(
                change, cs, dialect, resourceAccessor, csvReader, config, properties, modifyRules, quotingStrategy, warnings, isRollback: false, isDryRun: false, preParsedContexts);

            if (stmts.Count == 0)
            {
                continue;
            }

            if (stmts.Count == 1)
            {
                var stmt = stmts[0];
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
            else
            {
                try
                {
                    await connection.ExecuteBatchNonQueryAsync(stmts, tx, ct);
                }
                catch (Exception ex) when (ex is not DotSchemaException)
                {
                    throw new DatabaseExecutionException(
                        $"SQL execution failed in changeset '{cs.Key}': {ex.Message}",
                        null,
                        cs.Key,
                        ex);
                }
            }
        }
    }

    private readonly record struct CompiledCsvColumn(
        int CsvIndex,
        string ColumnName,
        string QuotedColumnName,
        LoadDataColumnType? ColumnType,
        bool AllowUpdate,
        bool IsPrimaryKey,
        string? NullPlaceholder,
        string? DefaultValue);

    private static CompiledCsvColumn[] CompileCsvColumns(
        IReadOnlyList<string> headers,
        IReadOnlyList<LoadDataColumnConfig> configs,
        IDatabaseDialect dialect,
        ObjectQuotingStrategy quotingStrategy,
        HashSet<string>? pkSet)
    {
        var compiled = new List<CompiledCsvColumn>(headers.Count);
        for (var i = 0; i < headers.Count; i++)
        {
            var header = headers[i];
            LoadDataColumnConfig? cfg = null;
            for (var j = 0; j < configs.Count; j++)
            {
                var candidate = configs[j];
                if ((candidate.Index.HasValue && candidate.Index.Value == i) ||
                    (!string.IsNullOrWhiteSpace(candidate.Header) && string.Equals(candidate.Header, header, StringComparison.OrdinalIgnoreCase)) ||
                    (!string.IsNullOrWhiteSpace(candidate.Name) && string.Equals(candidate.Name, header, StringComparison.OrdinalIgnoreCase)))
                {
                    cfg = candidate;
                    break;
                }
            }

            if (cfg?.Type == LoadDataColumnType.Skip)
            {
                continue;
            }

            var columnName = !string.IsNullOrWhiteSpace(cfg?.Name) ? cfg.Name : header;
            var defaultValue = cfg is null
                ? null
                : cfg.DefaultValue ?? cfg.DefaultValueNumeric ?? cfg.DefaultValueDate ?? cfg.DefaultValueComputed
                  ?? (cfg.DefaultValueBoolean.HasValue ? (cfg.DefaultValueBoolean.Value ? "true" : "false") : null);

            compiled.Add(new CompiledCsvColumn(
                CsvIndex: i,
                ColumnName: columnName,
                QuotedColumnName: dialect.QuoteIdentifier(columnName, quotingStrategy),
                ColumnType: cfg?.Type,
                AllowUpdate: cfg?.AllowUpdate ?? true,
                IsPrimaryKey: pkSet is not null && pkSet.Contains(columnName),
                NullPlaceholder: cfg?.NullPlaceholder,
                DefaultValue: defaultValue));
        }

        return [.. compiled];
    }

    private static string? ExtractRawCell(IReadOnlyList<string?> row, in CompiledCsvColumn col)
    {
        var rawVal = col.CsvIndex < row.Count ? row[col.CsvIndex] : null;
        if (col.NullPlaceholder is not null && string.Equals(rawVal, col.NullPlaceholder, StringComparison.Ordinal))
        {
            rawVal = null;
        }

        if (string.IsNullOrEmpty(rawVal) && col.DefaultValue is not null)
        {
            rawVal = col.DefaultValue;
        }

        return rawVal;
    }

    private static IReadOnlyList<SqlStatement> GenerateLoadDataStatements(
        LoadDataChange loadData,
        ChangeSet changeSet,
        IDatabaseDialect dialect,
        IResourceAccessor resourceAccessor,
        ICsvReader csvReader,
        DotSchemaConfiguration config,
        ObjectQuotingStrategy quotingStrategy,
        bool isUpdate,
        bool allowMultiRowBatch)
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

        HashSet<string>? pkSet = null;
        var onlyUpdate = false;
        if (isUpdate && loadData is LoadUpdateDataChange lu)
        {
            var pkCols = lu.PrimaryKey.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (pkCols.Length > 0)
            {
                pkSet = new HashSet<string>(pkCols, StringComparer.OrdinalIgnoreCase);
            }

            onlyUpdate = lu.OnlyUpdate;
        }

        var cols = CompileCsvColumns(csv.Headers, loadData.Columns, dialect, quotingStrategy, pkSet);
        if (cols.Length == 0)
        {
            return [];
        }

        var insertColsSb = new StringBuilder();
        for (var c = 0; c < cols.Length; c++)
        {
            if (c > 0)
            {
                insertColsSb.Append(", ");
            }

            insertColsSb.Append(cols[c].QuotedColumnName);
        }

        var insertPrefix = $"INSERT INTO {table} ({insertColsSb}) VALUES ";
        var sb = new StringBuilder(256);

        if (!isUpdate && allowMultiRowBatch && dialect.MaxBatchInsertRows > 1)
        {
            var chunkSize = Math.Min(dialect.MaxBatchInsertRows, Math.Max(1, 900 / cols.Length));
            if (chunkSize > 1)
            {
                var batched = new List<SqlStatement>((csv.Rows.Count + chunkSize - 1) / chunkSize);
                var rowIdx = 0;
                while (rowIdx < csv.Rows.Count)
                {
                    var end = Math.Min(rowIdx + chunkSize, csv.Rows.Count);
                    sb.Clear();
                    sb.Append(insertPrefix);
                    for (var r = rowIdx; r < end; r++)
                    {
                        if (r > rowIdx)
                        {
                            sb.Append(", ");
                        }

                        AppendRowTuple(sb, dialect, csv.Rows[r], cols);
                    }

                    batched.Add(new SqlStatement(sb.ToString()));
                    rowIdx = end;
                }

                return batched;
            }
        }

        var statements = new List<SqlStatement>(isUpdate && pkSet is not null && !onlyUpdate ? csv.Rows.Count * 2 : csv.Rows.Count);
        var hasUpdateCols = false;
        var hasPkCols = false;
        if (isUpdate && pkSet is not null)
        {
            for (var c = 0; c < cols.Length; c++)
            {
                if (cols[c].IsPrimaryKey)
                {
                    hasPkCols = true;
                }
                else if (cols[c].AllowUpdate)
                {
                    hasUpdateCols = true;
                }
            }
        }

        for (var r = 0; r < csv.Rows.Count; r++)
        {
            var row = csv.Rows[r];
            if (isUpdate && pkSet is not null)
            {
                if (hasUpdateCols && hasPkCols)
                {
                    sb.Clear();
                    sb.Append("UPDATE ").Append(table).Append(" SET ");
                    var firstSet = true;
                    for (var c = 0; c < cols.Length; c++)
                    {
                        ref readonly var col = ref cols[c];
                        if (col.IsPrimaryKey || !col.AllowUpdate)
                        {
                            continue;
                        }

                        if (!firstSet)
                        {
                            sb.Append(", ");
                        }

                        firstSet = false;
                        sb.Append(col.QuotedColumnName).Append(" = ");
                        AppendFormattedCell(sb, dialect, ExtractRawCell(row, col), col.ColumnType);
                    }

                    sb.Append(" WHERE ");
                    var firstWhere = true;
                    for (var c = 0; c < cols.Length; c++)
                    {
                        ref readonly var col = ref cols[c];
                        if (!col.IsPrimaryKey)
                        {
                            continue;
                        }

                        if (!firstWhere)
                        {
                            sb.Append(" AND ");
                        }

                        firstWhere = false;
                        sb.Append(col.QuotedColumnName).Append(" = ");
                        AppendFormattedCell(sb, dialect, ExtractRawCell(row, col), col.ColumnType);
                    }

                    statements.Add(new SqlStatement(sb.ToString()));
                }

                if (!onlyUpdate)
                {
                    sb.Clear();
                    sb.Append(insertPrefix);
                    AppendRowTuple(sb, dialect, row, cols);
                    statements.Add(new SqlStatement(sb.ToString()));
                }
            }
            else
            {
                sb.Clear();
                sb.Append(insertPrefix);
                AppendRowTuple(sb, dialect, row, cols);
                statements.Add(new SqlStatement(sb.ToString()));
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
        IEnumerable<string>? preParsedContexts,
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
        var pkSet = pkCols.Length > 0 ? new HashSet<string>(pkCols, StringComparer.OrdinalIgnoreCase) : null;
        var cols = CompileCsvColumns(csv.Headers, loadUpdate.Columns, dialect, quotingStrategy, pkSet);
        if (cols.Length == 0)
        {
            return;
        }

        // Fast path: native single-statement upsert with prepared parameterized batch execution.
        if (!loadUpdate.OnlyUpdate && modifyRules.Count == 0 && dialect.SupportsNativeUpsert && pkSet is not null)
        {
            var hasExpressionColumn = false;
            var allQuoted = new string[cols.Length];
            var pkQuoted = new List<string>(pkCols.Length);
            var updateQuoted = new List<string>(cols.Length);
            var placeholders = new string[cols.Length];

            for (var c = 0; c < cols.Length; c++)
            {
                ref readonly var col = ref cols[c];
                if (col.ColumnType is LoadDataColumnType.Computed or LoadDataColumnType.Sequence)
                {
                    hasExpressionColumn = true;
                    break;
                }

                allQuoted[c] = col.QuotedColumnName;
                placeholders[c] = $"@p{c}";
                if (col.IsPrimaryKey)
                {
                    pkQuoted.Add(col.QuotedColumnName);
                }
                else if (col.AllowUpdate)
                {
                    updateQuoted.Add(col.QuotedColumnName);
                }
            }

            if (!hasExpressionColumn && pkQuoted.Count > 0)
            {
                var upsertSql = dialect.GenerateUpsertSql(table, allQuoted, pkQuoted, updateQuoted, placeholders);
                if (!string.IsNullOrWhiteSpace(upsertSql))
                {
                    var paramSets = new List<IReadOnlyList<SqlParameterValue>>(csv.Rows.Count);
                    for (var r = 0; r < csv.Rows.Count; r++)
                    {
                        var row = csv.Rows[r];
                        var rowParams = new SqlParameterValue[cols.Length];
                        for (var c = 0; c < cols.Length; c++)
                        {
                            ref readonly var col = ref cols[c];
                            var rawVal = ExtractRawCell(row, col);
                            rowParams[c] = new SqlParameterValue(placeholders[c], CoerceParameterValue(rawVal, col.ColumnType), col.ColumnType);
                        }

                        paramSets.Add(rowParams);
                    }

                    await connection.ExecuteParameterizedBatchAsync(upsertSql, paramSets, tx, ct);
                    return;
                }
            }
        }

        // Fallback path for OnlyUpdate=true, modifySql rules, expression columns, or dialects without native upsert.
        var runtimeContexts = preParsedContexts ?? (string.IsNullOrWhiteSpace(config.Contexts)
            ? null
            : BooleanExpressionEvaluator.ParseTermList(config.Contexts));

        var hasPkCols = false;
        var hasUpdateCols = false;
        var insertColsSb = new StringBuilder();
        for (var c = 0; c < cols.Length; c++)
        {
            if (c > 0)
            {
                insertColsSb.Append(", ");
            }

            insertColsSb.Append(cols[c].QuotedColumnName);
            if (cols[c].IsPrimaryKey)
            {
                hasPkCols = true;
            }
            else if (cols[c].AllowUpdate)
            {
                hasUpdateCols = true;
            }
        }

        var insertPrefix = $"INSERT INTO {table} ({insertColsSb}) VALUES ";
        var whereSb = new StringBuilder(128);
        var sqlSb = new StringBuilder(256);

        for (var r = 0; r < csv.Rows.Count; r++)
        {
            ct.ThrowIfCancellationRequested();
            var row = csv.Rows[r];
            var exists = false;
            if (hasPkCols)
            {
                whereSb.Clear();
                var firstWhere = true;
                for (var c = 0; c < cols.Length; c++)
                {
                    ref readonly var col = ref cols[c];
                    if (!col.IsPrimaryKey)
                    {
                        continue;
                    }

                    if (!firstWhere)
                    {
                        whereSb.Append(" AND ");
                    }

                    firstWhere = false;
                    whereSb.Append(col.QuotedColumnName).Append(" = ");
                    AppendFormattedCell(whereSb, dialect, ExtractRawCell(row, col), col.ColumnType);
                }

                sqlSb.Clear();
                sqlSb.Append("SELECT COUNT(*) FROM ").Append(table).Append(" WHERE ").Append(whereSb);
                var rawCount = await connection.ExecuteScalarAsync(sqlSb.ToString(), transaction: tx, ct: ct);
                exists = Convert.ToInt64(rawCount ?? 0, CultureInfo.InvariantCulture) > 0;
            }

            string sql;
            if (exists)
            {
                if (!hasUpdateCols)
                {
                    continue;
                }

                sqlSb.Clear();
                sqlSb.Append("UPDATE ").Append(table).Append(" SET ");
                var firstSet = true;
                for (var c = 0; c < cols.Length; c++)
                {
                    ref readonly var col = ref cols[c];
                    if (col.IsPrimaryKey || !col.AllowUpdate)
                    {
                        continue;
                    }

                    if (!firstSet)
                    {
                        sqlSb.Append(", ");
                    }

                    firstSet = false;
                    sqlSb.Append(col.QuotedColumnName).Append(" = ");
                    AppendFormattedCell(sqlSb, dialect, ExtractRawCell(row, col), col.ColumnType);
                }

                sqlSb.Append(" WHERE ").Append(whereSb);
                sql = sqlSb.ToString();
            }
            else if (!loadUpdate.OnlyUpdate)
            {
                sqlSb.Clear();
                sqlSb.Append(insertPrefix);
                AppendRowTuple(sqlSb, dialect, row, cols);
                sql = sqlSb.ToString();
            }
            else
            {
                continue;
            }

            if (modifyRules.Count > 0)
            {
                sql = ModifySqlApplier.Apply(sql, modifyRules, dialect.Name, runtimeContexts, config.LabelFilter, isRollback: false);
            }

            await connection.ExecuteNonQueryAsync(sql, transaction: tx, ct: ct);
        }
    }

    private static void AppendRowTuple(
        StringBuilder sb,
        IDatabaseDialect dialect,
        IReadOnlyList<string?> row,
        CompiledCsvColumn[] cols)
    {
        sb.Append('(');
        for (var c = 0; c < cols.Length; c++)
        {
            if (c > 0)
            {
                sb.Append(", ");
            }

            ref readonly var col = ref cols[c];
            AppendFormattedCell(sb, dialect, ExtractRawCell(row, col), col.ColumnType);
        }

        sb.Append(')');
    }

    private static void AppendFormattedCell(
        StringBuilder sb,
        IDatabaseDialect dialect,
        string? raw,
        LoadDataColumnType? type)
    {
        if (raw is null || raw.Equals("NULL", StringComparison.OrdinalIgnoreCase))
        {
            sb.Append("NULL");
            return;
        }

        if (type is LoadDataColumnType.Computed or LoadDataColumnType.Sequence)
        {
            sb.Append(raw);
            return;
        }

        if (type == LoadDataColumnType.Numeric)
        {
            if (IsSimpleNumericLiteral(raw))
            {
                sb.Append(raw);
            }
            else if (decimal.TryParse(raw, NumberStyles.Any, CultureInfo.InvariantCulture, out var num))
            {
                sb.Append(CultureInfo.InvariantCulture, $"{num}");
            }
            else
            {
                sb.Append(dialect.FormatLiteral(raw, type));
            }

            return;
        }

        if (type == LoadDataColumnType.Boolean)
        {
            var boolVal = raw.Equals("true", StringComparison.OrdinalIgnoreCase) ||
                          raw == "1" ||
                          raw.Equals("yes", StringComparison.OrdinalIgnoreCase);
            sb.Append(dialect.FormatLiteral(boolVal, type));
            return;
        }

        if (type == LoadDataColumnType.Uuid && Guid.TryParse(raw, out var g))
        {
            sb.Append(dialect.FormatLiteral(g.ToString(), type));
            return;
        }

        sb.Append(dialect.FormatLiteral(raw, type));
    }

    private static bool IsSimpleNumericLiteral(string value)
    {
        if (value.Length == 0)
        {
            return false;
        }

        var i = 0;
        if (value[0] == '-')
        {
            if (value.Length == 1)
            {
                return false;
            }

            i = 1;
        }

        // Avoid leading-zero integer ambiguity (e.g. "007") while allowing "0" and "0.5".
        if (value[i] == '0' && i + 1 < value.Length && value[i + 1] != '.')
        {
            return false;
        }

        var seenDot = false;
        for (; i < value.Length; i++)
        {
            var ch = value[i];
            if ((uint)(ch - '0') <= 9)
            {
                continue;
            }

            if (ch == '.' && !seenDot && i > 0 && i + 1 < value.Length)
            {
                seenDot = true;
                continue;
            }

            return false;
        }

        return true;
    }

    private static object? CoerceParameterValue(string? raw, LoadDataColumnType? type)
    {
        if (raw is null || raw.Equals("NULL", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        return type switch
        {
            LoadDataColumnType.Numeric =>
                long.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var l) ? l
                : double.TryParse(raw, NumberStyles.Float | NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var d) ? d
                : raw,
            LoadDataColumnType.Boolean =>
                raw.Equals("true", StringComparison.OrdinalIgnoreCase) || raw == "1" || raw.Equals("yes", StringComparison.OrdinalIgnoreCase),
            LoadDataColumnType.Uuid =>
                Guid.TryParse(raw, out var g) ? g.ToString() : raw,
            _ => raw
        };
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
