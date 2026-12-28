using System.Diagnostics;
using System.Text;
using DotSchema.Core.Abstractions;
using DotSchema.Core.Exceptions;
using DotSchema.Core.Expressions;
using DotSchema.Core.Model;
using DotSchema.Core.Sql;

namespace DotSchema.Engine;

/// <summary>
/// Handles all rollback, future-rollback SQL, and update-testing-rollback operations.
/// </summary>
public sealed class RollbackEngine
{
    private readonly ChangeLogHistoryService _historyService;
    private readonly LockService _lockService;
    private readonly ChangeSetExecutor _executor;
    private readonly IAutoRollbackGenerator _autoRollbackGenerator;

    public RollbackEngine(
        ChangeLogHistoryService historyService,
        LockService lockService,
        ChangeSetExecutor executor,
        IAutoRollbackGenerator autoRollbackGenerator)
    {
        _historyService = historyService;
        _lockService = lockService;
        _executor = executor;
        _autoRollbackGenerator = autoRollbackGenerator;
    }

    public async Task<(RollbackResult Result, string? Sql)> RollbackToTagAsync(
        DatabaseChangeLog changeLog,
        string tag,
        IDatabaseConnection connection,
        IDatabaseDialect dialect,
        ISchemaIntrospector introspector,
        IResourceAccessor resourceAccessor,
        ICsvReader csvReader,
        DotSchemaConfiguration config,
        PropertySubstitutor properties,
        bool dryRunSql,
        CancellationToken ct = default)
    {
        await _historyService.EnsureTableExistsAsync(connection, dialect, introspector, config, ct);
        var ran = await _historyService.GetRanChangeSetsAsync(connection, dialect, config, ct: ct);

        var tagIdx = -1;
        for (var i = ran.Count - 1; i >= 0; i--)
        {
            if (string.Equals(ran[i].Tag, tag, StringComparison.Ordinal))
            {
                tagIdx = i;
                break;
            }
        }

        if (tagIdx < 0)
        {
            throw new DotSchemaException($"Tag '{tag}' does not exist in {config.ChangeLogTableName}.");
        }

        var targets = ran.Skip(tagIdx + 1).Reverse().ToList();
        return await ExecuteRollbackTargetsAsync(
            targets, changeLog, connection, dialect, introspector, resourceAccessor, csvReader, config, properties,
            dryRunSql, $"Rollback to '{tag}' Script", ct);
    }

    public async Task<(RollbackResult Result, string? Sql)> RollbackCountAsync(
        DatabaseChangeLog changeLog,
        int count,
        IDatabaseConnection connection,
        IDatabaseDialect dialect,
        ISchemaIntrospector introspector,
        IResourceAccessor resourceAccessor,
        ICsvReader csvReader,
        DotSchemaConfiguration config,
        PropertySubstitutor properties,
        bool dryRunSql,
        CancellationToken ct = default)
    {
        if (count < 0)
        {
            throw new ConfigurationException($"Rollback count must be non-negative (got {count}).");
        }

        await _historyService.EnsureTableExistsAsync(connection, dialect, introspector, config, ct);
        var ran = await _historyService.GetRanChangeSetsAsync(connection, dialect, config, ct: ct);
        var targets = ran.Reverse().Take(count).ToList();

        return await ExecuteRollbackTargetsAsync(
            targets, changeLog, connection, dialect, introspector, resourceAccessor, csvReader, config, properties,
            dryRunSql, $"Rollback {count} ChangeSets Script", ct);
    }

    public async Task<(RollbackResult Result, string? Sql)> RollbackToDateAsync(
        DatabaseChangeLog changeLog,
        DateTimeOffset targetDate,
        IDatabaseConnection connection,
        IDatabaseDialect dialect,
        ISchemaIntrospector introspector,
        IResourceAccessor resourceAccessor,
        ICsvReader csvReader,
        DotSchemaConfiguration config,
        PropertySubstitutor properties,
        bool dryRunSql,
        CancellationToken ct = default)
    {
        await _historyService.EnsureTableExistsAsync(connection, dialect, introspector, config, ct);
        var ran = await _historyService.GetRanChangeSetsAsync(connection, dialect, config, ct: ct);
        var targets = ran.Where(r => r.DateExecuted > targetDate).Reverse().ToList();

        return await ExecuteRollbackTargetsAsync(
            targets, changeLog, connection, dialect, introspector, resourceAccessor, csvReader, config, properties,
            dryRunSql, $"Rollback to {targetDate:u} Script", ct);
    }

    public async Task<(RollbackResult Result, string? Sql)> RollbackOneChangeSetAsync(
        DatabaseChangeLog changeLog,
        RollbackOneChangeSetRequest request,
        IDatabaseConnection connection,
        IDatabaseDialect dialect,
        ISchemaIntrospector introspector,
        IResourceAccessor resourceAccessor,
        ICsvReader csvReader,
        PropertySubstitutor properties,
        bool dryRunSql,
        CancellationToken ct = default)
    {
        await _historyService.EnsureTableExistsAsync(connection, dialect, introspector, config: request.Config, ct);
        var ran = await _historyService.GetRanChangeSetsAsync(connection, dialect, request.Config, ct: ct);
        var match = ran.LastOrDefault(r =>
            string.Equals(r.Id, request.ChangeSetId, StringComparison.Ordinal) &&
            string.Equals(r.Author, request.ChangeSetAuthor, StringComparison.Ordinal) &&
            (request.ChangeSetPath is null || string.Equals(r.FileName, request.ChangeSetPath, StringComparison.OrdinalIgnoreCase)));

        if (match is null)
        {
            throw new DotSchemaException($"ChangeSet '{request.ChangeSetPath ?? "*"}::{request.ChangeSetId}::{request.ChangeSetAuthor}' has not been executed.");
        }

        return await ExecuteRollbackTargetsAsync(
            [match], changeLog, connection, dialect, introspector, resourceAccessor, csvReader, request.Config, properties,
            dryRunSql, $"Rollback One ChangeSet ({match.Id}) Script", ct);
    }

    public async Task<(RollbackResult Result, string? Sql)> RollbackOneUpdateAsync(
        DatabaseChangeLog changeLog,
        RollbackOneUpdateRequest request,
        IDatabaseConnection connection,
        IDatabaseDialect dialect,
        ISchemaIntrospector introspector,
        IResourceAccessor resourceAccessor,
        ICsvReader csvReader,
        PropertySubstitutor properties,
        bool dryRunSql,
        CancellationToken ct = default)
    {
        await _historyService.EnsureTableExistsAsync(connection, dialect, introspector, request.Config, ct);
        var ran = await _historyService.GetRanChangeSetsAsync(connection, dialect, request.Config, ct: ct);
        if (ran.Count == 0)
        {
            return await ExecuteRollbackTargetsAsync(
                [], changeLog, connection, dialect, introspector, resourceAccessor, csvReader, request.Config, properties,
                dryRunSql, "Rollback One Update Script", ct);
        }

        var deploymentId = request.DeploymentId ?? ran[^1].DeploymentId;
        var targets = ran
            .Where(r => string.Equals(r.DeploymentId, deploymentId, StringComparison.Ordinal))
            .Reverse()
            .ToList();

        return await ExecuteRollbackTargetsAsync(
            targets, changeLog, connection, dialect, introspector, resourceAccessor, csvReader, request.Config, properties,
            dryRunSql, $"Rollback Deployment {deploymentId} Script", ct);
    }

    public async Task<SqlOutputResult> FutureRollbackSqlAsync(
        DatabaseChangeLog changeLog,
        IDatabaseConnection connection,
        IDatabaseDialect dialect,
        ISchemaIntrospector introspector,
        IResourceAccessor resourceAccessor,
        ICsvReader csvReader,
        DotSchemaConfiguration config,
        PropertySubstitutor properties,
        int? maxCount = null,
        string? fromTag = null,
        CancellationToken ct = default)
    {
        var tableExists = await introspector.TableExistsAsync(
            connection,
            config.LiquibaseSchemaName ?? config.DefaultSchemaName,
            config.ChangeLogTableName,
            ct);
        var ran = tableExists
            ? await _historyService.GetRanChangeSetsAsync(connection, dialect, config, ct: ct)
            : [];

        var pending = _executor.GetPendingChangeSets(
            changeLog, ran, config, dialect.Name, new ExecutionOptions { MaxCount = maxCount });

        if (fromTag is not null)
        {
            var tagIndex = -1;
            for (var i = 0; i < pending.Count; i++)
            {
                if (string.Equals(ChangeLogHistoryService.ExtractTag(pending[i]), fromTag, StringComparison.Ordinal))
                {
                    tagIndex = i;
                    break;
                }
            }

            if (tagIndex >= 0)
            {
                pending = pending.Skip(tagIndex + 1).ToList();
            }
        }

        var sb = new StringBuilder();
        var title = fromTag is not null ? $"Future Rollback From Tag '{fromTag}' Script" : "Future Rollback Script";
        ChangeSetExecutor.WriteScriptHeader(sb, title, changeLog.FilePath, dialect.Name);
        sb.AppendLine("-- Lock Database");
        sb.AppendLine(ChangeSetExecutor.EnsureSemicolon(_lockService.BuildAcquireLockSql(config, dialect).Sql));
        sb.AppendLine();

        var warnings = new List<string>();
        var summaries = new List<ChangeSetSummary>();

        foreach (var cs in pending.Reverse())
        {
            ct.ThrowIfCancellationRequested();
            sb.AppendLine($"-- Rolling Back ChangeSet: {cs.EffectiveFilePath}::{cs.Id}::{cs.Author}");
            var stmts = GenerateRollbackStatements(cs, changeLog, dialect, resourceAccessor, csvReader, config, properties, warnings, isDryRun: true);
            foreach (var stmt in stmts)
            {
                sb.AppendLine(ChangeSetExecutor.EnsureSemicolon(stmt.Sql));
            }

            sb.AppendLine(ChangeSetExecutor.EnsureSemicolon(
                _historyService.BuildDeleteSql(config, dialect, cs.Id, cs.Author, cs.EffectiveFilePath).Sql));
            sb.AppendLine();
            summaries.Add(ChangeSetExecutor.ToSummary(cs, null));
        }

        _executor.WriteLockRelease(sb, config, dialect);
        return new SqlOutputResult(sb.ToString(), summaries);
    }

    public async Task<UpdateResult> UpdateTestingRollbackAsync(
        DatabaseChangeLog changeLog,
        IDatabaseConnection connection,
        IDatabaseDialect dialect,
        ISchemaIntrospector introspector,
        IResourceAccessor resourceAccessor,
        ICsvReader csvReader,
        DotSchemaConfiguration config,
        PropertySubstitutor properties,
        CancellationToken ct = default)
    {
        var sw = Stopwatch.StartNew();
        await _historyService.EnsureTableExistsAsync(connection, dialect, introspector, config, ct);
        var beforeRan = await _historyService.GetRanChangeSetsAsync(connection, dialect, config, ct: ct);
        var beforeKeys = new HashSet<string>(beforeRan.Select(r => r.Key), StringComparer.OrdinalIgnoreCase);

        // 1. Apply pending changesets
        var (firstUpdate, _) = await _executor.ExecuteAsync(
            changeLog, connection, dialect, introspector, resourceAccessor, csvReader, config, properties,
            new ExecutionOptions(), ct);

        // 2. Roll back only newly applied changesets
        var afterFirst = await _historyService.GetRanChangeSetsAsync(connection, dialect, config, ct: ct);
        var newlyApplied = afterFirst.Where(r => !beforeKeys.Contains(r.Key)).Reverse().ToList();
        var (rollbackRes, _) = await ExecuteRollbackTargetsAsync(
            newlyApplied, changeLog, connection, dialect, introspector, resourceAccessor, csvReader, config, properties,
            dryRunSql: false, "Update Testing Rollback", ct);

        // 3. Re-apply pending changesets
        var (finalUpdate, _) = await _executor.ExecuteAsync(
            changeLog, connection, dialect, introspector, resourceAccessor, csvReader, config, properties,
            new ExecutionOptions(), ct);

        sw.Stop();
        var warnings = new List<string>(firstUpdate.Warnings);
        warnings.AddRange(rollbackRes.Warnings);
        warnings.AddRange(finalUpdate.Warnings);

        return finalUpdate with
        {
            DurationMs = sw.ElapsedMilliseconds,
            Warnings = warnings
        };
    }

    public IReadOnlyList<SqlStatement> GenerateRollbackStatements(
        ChangeSet changeSet,
        DatabaseChangeLog changeLog,
        IDatabaseDialect dialect,
        IResourceAccessor resourceAccessor,
        ICsvReader csvReader,
        DotSchemaConfiguration config,
        PropertySubstitutor properties,
        List<string> warnings,
        bool isDryRun)
    {
        var modifyRules = ChangeSetExecutor.CombineModifySqlRules(changeLog, changeSet);
        var quotingStrategy = changeSet.ObjectQuotingStrategy ?? changeLog.ObjectQuotingStrategy ?? ObjectQuotingStrategy.Legacy;
        var statements = new List<SqlStatement>();

        if (changeSet.Rollbacks.Count > 0)
        {
            foreach (var rb in changeSet.Rollbacks)
            {
                if (rb.IsExplicitEmpty)
                {
                    continue;
                }

                if (!string.IsNullOrWhiteSpace(rb.RawSql))
                {
                    var resolvedSql = properties.SubstituteRequired(rb.RawSql);
                    var split = SqlSplitter.Split(resolvedSql, rb.SplitStatements, rb.StripComments, rb.EndDelimiter)
                        .Select(s => new SqlStatement(s))
                        .ToList();
                    var runtimeContexts = string.IsNullOrWhiteSpace(config.Contexts)
                        ? null
                        : BooleanExpressionEvaluator.ParseTermList(config.Contexts);
                    statements.AddRange(ModifySqlApplier.Apply(split, modifyRules, dialect.Name, runtimeContexts, config.LabelFilter, isRollback: true));
                }

                if (rb.Changes.Count > 0)
                {
                    foreach (var change in rb.Changes)
                    {
                        statements.AddRange(_executor.GenerateStatementsForChange(
                            change, changeSet, dialect, resourceAccessor, csvReader, config, properties, modifyRules, quotingStrategy, warnings, isRollback: true, isDryRun));
                    }
                }

                if (!string.IsNullOrWhiteSpace(rb.ChangeSetId))
                {
                    var referenced = changeLog.ChangeSets.FirstOrDefault(cs =>
                        string.Equals(cs.Id, rb.ChangeSetId, StringComparison.Ordinal) &&
                        (rb.ChangeSetAuthor is null || string.Equals(cs.Author, rb.ChangeSetAuthor, StringComparison.Ordinal)) &&
                        (rb.ChangeSetPath is null || string.Equals(cs.EffectiveFilePath, rb.ChangeSetPath, StringComparison.OrdinalIgnoreCase)));

                    if (referenced is null)
                    {
                        throw new RollbackImpossibleException(
                            changeSet.Key,
                            $"Referenced rollback changeset '{rb.ChangeSetPath ?? "*"}::{rb.ChangeSetId}::{rb.ChangeSetAuthor}' was not found.");
                    }

                    var refModify = ChangeSetExecutor.CombineModifySqlRules(changeLog, referenced);
                    var refQuoting = referenced.ObjectQuotingStrategy ?? changeLog.ObjectQuotingStrategy ?? ObjectQuotingStrategy.Legacy;
                    foreach (var change in referenced.Changes)
                    {
                        statements.AddRange(_executor.GenerateStatementsForChange(
                            change, referenced, dialect, resourceAccessor, csvReader, config, properties, refModify, refQuoting, warnings, isRollback: true, isDryRun));
                    }
                }
            }

            return statements;
        }

        // Auto-rollback in reverse order of changes
        for (var i = changeSet.Changes.Count - 1; i >= 0; i--)
        {
            var change = changeSet.Changes[i];
            if (change is Core.Changes.CustomChange or Core.Changes.TagDatabaseChange or Core.Changes.EmptyChange or Core.Changes.OutputChange)
            {
                statements.AddRange(_executor.GenerateStatementsForChange(
                    change, changeSet, dialect, resourceAccessor, csvReader, config, properties, modifyRules, quotingStrategy, warnings, isRollback: true, isDryRun));
                continue;
            }

            if (!_autoRollbackGenerator.SupportsAutoRollback(change))
            {
                throw new RollbackImpossibleException(
                    changeSet.Key,
                    $"Change '{change.ChangeName}' does not support auto-rollback and no explicit rollback was specified.");
            }

            var rollbackChanges = _autoRollbackGenerator.GenerateRollbackChanges(change);
            if (rollbackChanges is null)
            {
                throw new RollbackImpossibleException(
                    changeSet.Key,
                    $"Auto-rollback generator returned no changes for '{change.ChangeName}'.");
            }

            foreach (var rbChange in rollbackChanges)
            {
                statements.AddRange(_executor.GenerateStatementsForChange(
                    rbChange, changeSet, dialect, resourceAccessor, csvReader, config, properties, modifyRules, quotingStrategy, warnings, isRollback: true, isDryRun));
            }
        }

        return statements;
    }

    private async Task<(RollbackResult Result, string? Sql)> ExecuteRollbackTargetsAsync(
        IReadOnlyList<RanChangeSet> targets,
        DatabaseChangeLog changeLog,
        IDatabaseConnection connection,
        IDatabaseDialect dialect,
        ISchemaIntrospector introspector,
        IResourceAccessor resourceAccessor,
        ICsvReader csvReader,
        DotSchemaConfiguration config,
        PropertySubstitutor properties,
        bool dryRunSql,
        string scriptTitle,
        CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        var warnings = new List<string>();
        var rolledBack = new List<ChangeSetSummary>();
        var sb = dryRunSql ? new StringBuilder() : null;

        var byKey = new Dictionary<string, ChangeSet>(StringComparer.OrdinalIgnoreCase);
        foreach (var cs in changeLog.ChangeSets)
        {
            byKey[cs.Key] = cs;
        }

        LockService.LockScope? lockScope = null;
        if (!dryRunSql)
        {
            lockScope = await _lockService.AcquireScopeAsync(connection, dialect, introspector, config, ct);
        }

        try
        {
            if (sb is not null)
            {
                ChangeSetExecutor.WriteScriptHeader(sb, scriptTitle, changeLog.FilePath, dialect.Name);
                sb.AppendLine("-- Lock Database");
                sb.AppendLine(ChangeSetExecutor.EnsureSemicolon(_lockService.BuildAcquireLockSql(config, dialect).Sql));
                sb.AppendLine();
            }

            foreach (var ran in targets)
            {
                ct.ThrowIfCancellationRequested();

                if (!byKey.TryGetValue(ran.Key, out var cs))
                {
                    if (ran.ExecType == ExecType.MarkRan || ran.Author == "dotschema")
                    {
                        // Synthetic tag row or mark-ran row without changelog entry
                        if (sb is not null)
                        {
                            sb.AppendLine($"-- Removing tracking row without changelog definition: {ran.Key}");
                            sb.AppendLine(ChangeSetExecutor.EnsureSemicolon(_historyService.BuildDeleteSql(config, dialect, ran.Id, ran.Author, ran.FileName).Sql));
                            sb.AppendLine();
                        }
                        else
                        {
                            await _historyService.RemoveChangeSetAsync(connection, dialect, config, ran, ct: ct);
                        }

                        rolledBack.Add(ChangeSetExecutor.ToSummary(ran));
                        continue;
                    }

                    throw new RollbackImpossibleException(ran.Key, "ChangeSet was not found in the loaded changelog.");
                }

                var stmts = ran.ExecType == ExecType.MarkRan
                    ? []
                    : GenerateRollbackStatements(cs, changeLog, dialect, resourceAccessor, csvReader, config, properties, warnings, dryRunSql);

                if (sb is not null)
                {
                    sb.AppendLine($"-- Rolling Back ChangeSet: {ran.Key}");
                    foreach (var stmt in stmts)
                    {
                        sb.AppendLine(ChangeSetExecutor.EnsureSemicolon(stmt.Sql));
                    }

                    sb.AppendLine(ChangeSetExecutor.EnsureSemicolon(
                        _historyService.BuildDeleteSql(config, dialect, ran.Id, ran.Author, ran.FileName).Sql));
                    sb.AppendLine();
                }
                else
                {
                    var useTx = cs.RunInTransaction && dialect.SupportsDdlTransactions;
                    IDatabaseTransaction? tx = null;
                    try
                    {
                        if (useTx)
                        {
                            tx = await connection.BeginTransactionAsync(ct);
                        }

                        foreach (var stmt in stmts)
                        {
                            await connection.ExecuteNonQueryAsync(stmt.Sql, stmt.Parameters, tx, ct);
                        }

                        await _historyService.RemoveChangeSetAsync(connection, dialect, config, ran, tx, ct);

                        if (tx is not null)
                        {
                            await tx.CommitAsync(ct);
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
                                // Preserve original exception.
                            }
                        }

                        if (ex is DotSchemaException)
                        {
                            throw;
                        }

                        throw new DatabaseExecutionException(
                            $"Rollback failed for changeset '{ran.Key}': {ex.Message}",
                            failedSql: null,
                            changeSetKey: ran.Key,
                            innerException: ex);
                    }
                    finally
                    {
                        if (tx is not null)
                        {
                            await tx.DisposeAsync();
                        }
                    }
                }

                rolledBack.Add(ChangeSetExecutor.ToSummary(ran));
            }

            if (sb is not null)
            {
                _executor.WriteLockRelease(sb, config, dialect);
            }

            sw.Stop();
            return (new RollbackResult(true, rolledBack, sw.ElapsedMilliseconds, warnings), sb?.ToString());
        }
        finally
        {
            if (lockScope is not null)
            {
                await lockScope.DisposeAsync();
            }
        }
    }
}
