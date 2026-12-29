using Dbm.Core.Model;
using Dbm.Core.Snapshot;

namespace Dbm.Core.Abstractions;

// ─── Requests ────────────────────────────────────────────────────────────────

public sealed record UpdateRequest(DbmConfiguration Config);

public sealed record UpdateCountRequest(DbmConfiguration Config, int Count);

public sealed record UpdateToTagRequest(DbmConfiguration Config, string Tag);

public sealed record UpdateOneChangeSetRequest(
    DbmConfiguration Config,
    string ChangeSetId,
    string ChangeSetAuthor,
    string? ChangeSetPath = null);

public sealed record RollbackToTagRequest(DbmConfiguration Config, string Tag);

public sealed record RollbackCountRequest(DbmConfiguration Config, int Count);

public sealed record RollbackToDateRequest(DbmConfiguration Config, DateTimeOffset Date);

public sealed record RollbackOneChangeSetRequest(
    DbmConfiguration Config,
    string ChangeSetId,
    string ChangeSetAuthor,
    string? ChangeSetPath = null,
    bool Force = false);

public sealed record RollbackOneUpdateRequest(
    DbmConfiguration Config,
    string? DeploymentId = null,
    bool Force = false);

public sealed record FutureRollbackRequest(DbmConfiguration Config);

public sealed record FutureRollbackCountRequest(DbmConfiguration Config, int Count);

public sealed record FutureRollbackFromTagRequest(DbmConfiguration Config, string Tag);

public sealed record StatusRequest(DbmConfiguration Config, bool Verbose = false);

public sealed record CalculateChecksumRequest(
    DbmConfiguration Config,
    string ChangeSetIdentifier);

public sealed record TagRequest(DbmConfiguration Config, string Tag);

public sealed record DropAllRequest(DbmConfiguration Config, string? Schemas = null);

public sealed record ExecuteSqlRequest(
    DbmConfiguration Config,
    string? Sql = null,
    string? SqlFile = null,
    string? Delimiter = null);

public sealed record SnapshotRequest(
    DbmConfiguration Config,
    string? Format = "json",
    string? Schemas = null);

public sealed record DiffRequest(
    DbmConfiguration Config,
    string? DiffTypes = null,
    string? Format = "text");

public sealed record DiffChangeLogRequest(
    DbmConfiguration Config,
    string OutputChangeLogFile,
    string? DiffTypes = null,
    string? Author = null);

public sealed record GenerateChangeLogRequest(
    DbmConfiguration Config,
    string OutputChangeLogFile,
    string? DiffTypes = null,
    string? Author = null);

public sealed record DbDocRequest(
    DbmConfiguration Config,
    string OutputDirectory);

public sealed record ChecksRunRequest(
    DbmConfiguration Config,
    string? ChecksScope = null,
    string? Format = "text");

public sealed record FlowRequest(
    DbmConfiguration Config,
    string FlowFile);

public sealed record ConvertChangeLogRequest(
    DbmConfiguration Config,
    string SourceChangeLogFile,
    string TargetChangeLogFile,
    string? TargetFormat = null);

// ─── Results (All AOT-JSON Serializable via DbmJsonContext) ─────────────

public sealed record ChangeSetSummary(
    string Id,
    string Author,
    string FilePath,
    string? Description = null,
    string? Checksum = null,
    ExecType? ExecType = null,
    string? Message = null);

public sealed record UpdateResult(
    bool Success,
    string? DeploymentId,
    IReadOnlyList<ChangeSetSummary> ExecutedChangeSets,
    IReadOnlyList<ChangeSetSummary> SkippedChangeSets,
    long DurationMs,
    IReadOnlyList<string> Warnings);

public sealed record RollbackResult(
    bool Success,
    IReadOnlyList<ChangeSetSummary> RolledBackChangeSets,
    long DurationMs,
    IReadOnlyList<string> Warnings);

public sealed record SqlOutputResult(
    string Sql,
    IReadOnlyList<ChangeSetSummary> IncludedChangeSets);

public sealed record ValidationResult(
    bool IsValid,
    IReadOnlyList<string> Errors,
    IReadOnlyList<string> Warnings);

public sealed record StatusResult(
    int PendingCount,
    IReadOnlyList<ChangeSetSummary> PendingChangeSets,
    string Summary);

public sealed record UnexpectedChangeSetsResult(
    int UnexpectedCount,
    IReadOnlyList<ChangeSetSummary> UnexpectedChangeSets);

public sealed record HistoryResult(
    IReadOnlyList<RanChangeSet> Deployments);

public sealed record CalculateChecksumResult(
    string ChangeSetKey,
    string Checksum);

public sealed record OperationResult(
    bool Success,
    string Message);

public sealed record TagExistsResult(
    string Tag,
    bool Exists);

public sealed record LocksResult(
    IReadOnlyList<DatabaseChangeLogLock> Locks);

public sealed record ExecuteSqlResult(
    bool Success,
    int StatementsExecuted,
    IReadOnlyList<string> OutputLines);

public sealed record SnapshotResult(
    DatabaseSnapshot Snapshot,
    string FormattedOutput);

public sealed record ChangeLogGenerationResult(
    string OutputFile,
    string Format,
    int ChangeSetCount,
    string Content);

public sealed record DbDocResult(
    string OutputDirectory,
    IReadOnlyList<string> GeneratedFiles);

public sealed record PolicyCheckDefinition(
    string ShortName,
    string Name,
    string Severity,
    string Scope,
    string Description);

public sealed record PolicyCheckFinding(
    string CheckShortName,
    string Severity,
    string Message,
    string? ChangeSetKey = null,
    string? ObjectName = null);

public sealed record ChecksListResult(
    IReadOnlyList<PolicyCheckDefinition> Checks);

public sealed record ChecksRunResult(
    bool Passed,
    int TotalChecksExecuted,
    IReadOnlyList<PolicyCheckFinding> Findings);

public sealed record FlowActionOutcome(
    string StageName,
    string ActionType,
    string? Command,
    bool Success,
    string? Message = null);

public sealed record FlowResult(
    bool Success,
    IReadOnlyList<FlowActionOutcome> Outcomes);

// ─── Primary Engine Service Contract ─────────────────────────────────────────

public interface IDbmService
{
    // Update commands
    Task<UpdateResult> UpdateAsync(UpdateRequest request, CancellationToken ct = default);
    Task<SqlOutputResult> UpdateSqlAsync(UpdateRequest request, CancellationToken ct = default);
    Task<UpdateResult> UpdateCountAsync(UpdateCountRequest request, CancellationToken ct = default);
    Task<SqlOutputResult> UpdateCountSqlAsync(UpdateCountRequest request, CancellationToken ct = default);
    Task<UpdateResult> UpdateToTagAsync(UpdateToTagRequest request, CancellationToken ct = default);
    Task<SqlOutputResult> UpdateToTagSqlAsync(UpdateToTagRequest request, CancellationToken ct = default);
    Task<UpdateResult> UpdateOneChangeSetAsync(UpdateOneChangeSetRequest request, CancellationToken ct = default);
    Task<SqlOutputResult> UpdateOneChangeSetSqlAsync(UpdateOneChangeSetRequest request, CancellationToken ct = default);
    Task<UpdateResult> UpdateTestingRollbackAsync(UpdateRequest request, CancellationToken ct = default);

    // Rollback commands
    Task<RollbackResult> RollbackAsync(RollbackToTagRequest request, CancellationToken ct = default);
    Task<SqlOutputResult> RollbackSqlAsync(RollbackToTagRequest request, CancellationToken ct = default);
    Task<RollbackResult> RollbackCountAsync(RollbackCountRequest request, CancellationToken ct = default);
    Task<SqlOutputResult> RollbackCountSqlAsync(RollbackCountRequest request, CancellationToken ct = default);
    Task<RollbackResult> RollbackToDateAsync(RollbackToDateRequest request, CancellationToken ct = default);
    Task<SqlOutputResult> RollbackToDateSqlAsync(RollbackToDateRequest request, CancellationToken ct = default);
    Task<RollbackResult> RollbackOneChangeSetAsync(RollbackOneChangeSetRequest request, CancellationToken ct = default);
    Task<SqlOutputResult> RollbackOneChangeSetSqlAsync(RollbackOneChangeSetRequest request, CancellationToken ct = default);
    Task<RollbackResult> RollbackOneUpdateAsync(RollbackOneUpdateRequest request, CancellationToken ct = default);
    Task<SqlOutputResult> RollbackOneUpdateSqlAsync(RollbackOneUpdateRequest request, CancellationToken ct = default);
    Task<SqlOutputResult> FutureRollbackSqlAsync(FutureRollbackRequest request, CancellationToken ct = default);
    Task<SqlOutputResult> FutureRollbackCountSqlAsync(FutureRollbackCountRequest request, CancellationToken ct = default);
    Task<SqlOutputResult> FutureRollbackFromTagSqlAsync(FutureRollbackFromTagRequest request, CancellationToken ct = default);

    // Inspection, validation, sync, tags, locks, utility commands
    Task<ValidationResult> ValidateAsync(DbmConfiguration config, CancellationToken ct = default);
    Task<StatusResult> StatusAsync(StatusRequest request, CancellationToken ct = default);
    Task<UnexpectedChangeSetsResult> UnexpectedChangeSetsAsync(StatusRequest request, CancellationToken ct = default);
    Task<HistoryResult> HistoryAsync(DbmConfiguration config, CancellationToken ct = default);
    Task<CalculateChecksumResult> CalculateChecksumAsync(CalculateChecksumRequest request, CancellationToken ct = default);
    Task<OperationResult> ClearChecksumsAsync(DbmConfiguration config, CancellationToken ct = default);
    Task<UpdateResult> ChangeLogSyncAsync(UpdateRequest request, CancellationToken ct = default);
    Task<SqlOutputResult> ChangeLogSyncSqlAsync(UpdateRequest request, CancellationToken ct = default);
    Task<UpdateResult> ChangeLogSyncCountAsync(UpdateCountRequest request, CancellationToken ct = default);
    Task<SqlOutputResult> ChangeLogSyncCountSqlAsync(UpdateCountRequest request, CancellationToken ct = default);
    Task<UpdateResult> ChangeLogSyncToTagAsync(UpdateToTagRequest request, CancellationToken ct = default);
    Task<SqlOutputResult> ChangeLogSyncToTagSqlAsync(UpdateToTagRequest request, CancellationToken ct = default);
    Task<UpdateResult> MarkNextChangeSetRanAsync(DbmConfiguration config, CancellationToken ct = default);
    Task<SqlOutputResult> MarkNextChangeSetRanSqlAsync(DbmConfiguration config, CancellationToken ct = default);
    Task<OperationResult> TagAsync(TagRequest request, CancellationToken ct = default);
    Task<TagExistsResult> TagExistsAsync(TagRequest request, CancellationToken ct = default);
    Task<LocksResult> ListLocksAsync(DbmConfiguration config, CancellationToken ct = default);
    Task<OperationResult> ReleaseLocksAsync(DbmConfiguration config, CancellationToken ct = default);
    Task<OperationResult> DropAllAsync(DropAllRequest request, CancellationToken ct = default);
    Task<ExecuteSqlResult> ExecuteSqlAsync(ExecuteSqlRequest request, CancellationToken ct = default);

    // Snapshot, diff, changelog generation, documentation, checks, flow, conversion
    Task<SnapshotResult> SnapshotAsync(SnapshotRequest request, CancellationToken ct = default);
    Task<SnapshotResult> SnapshotReferenceAsync(SnapshotRequest request, CancellationToken ct = default);
    Task<DiffResult> DiffAsync(DiffRequest request, CancellationToken ct = default);
    Task<ChangeLogGenerationResult> DiffChangeLogAsync(DiffChangeLogRequest request, CancellationToken ct = default);
    Task<ChangeLogGenerationResult> GenerateChangeLogAsync(GenerateChangeLogRequest request, CancellationToken ct = default);
    Task<DbDocResult> DbDocAsync(DbDocRequest request, CancellationToken ct = default);
    Task<ChecksRunResult> ChecksRunAsync(ChecksRunRequest request, CancellationToken ct = default);
    Task<ChecksListResult> ChecksShowAsync(CancellationToken ct = default);
    Task<FlowResult> FlowAsync(FlowRequest request, CancellationToken ct = default);
    Task<ValidationResult> FlowValidateAsync(FlowRequest request, CancellationToken ct = default);
    Task<ChangeLogGenerationResult> ConvertChangeLogAsync(ConvertChangeLogRequest request, CancellationToken ct = default);
}
