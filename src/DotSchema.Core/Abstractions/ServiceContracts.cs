using DotSchema.Core.Model;
using DotSchema.Core.Snapshot;

namespace DotSchema.Core.Abstractions;

// ─── Requests ────────────────────────────────────────────────────────────────

public sealed record UpdateRequest(DotSchemaConfiguration Config);

public sealed record UpdateCountRequest(DotSchemaConfiguration Config, int Count);

public sealed record UpdateToTagRequest(DotSchemaConfiguration Config, string Tag);

public sealed record UpdateOneChangeSetRequest(
    DotSchemaConfiguration Config,
    string ChangeSetId,
    string ChangeSetAuthor,
    string? ChangeSetPath = null);

public sealed record RollbackToTagRequest(DotSchemaConfiguration Config, string Tag);

public sealed record RollbackCountRequest(DotSchemaConfiguration Config, int Count);

public sealed record RollbackToDateRequest(DotSchemaConfiguration Config, DateTimeOffset Date);

public sealed record RollbackOneChangeSetRequest(
    DotSchemaConfiguration Config,
    string ChangeSetId,
    string ChangeSetAuthor,
    string? ChangeSetPath = null,
    bool Force = false);

public sealed record RollbackOneUpdateRequest(
    DotSchemaConfiguration Config,
    string? DeploymentId = null,
    bool Force = false);

public sealed record FutureRollbackRequest(DotSchemaConfiguration Config);

public sealed record FutureRollbackCountRequest(DotSchemaConfiguration Config, int Count);

public sealed record FutureRollbackFromTagRequest(DotSchemaConfiguration Config, string Tag);

public sealed record StatusRequest(DotSchemaConfiguration Config, bool Verbose = false);

public sealed record CalculateChecksumRequest(
    DotSchemaConfiguration Config,
    string ChangeSetIdentifier);

public sealed record TagRequest(DotSchemaConfiguration Config, string Tag);

public sealed record DropAllRequest(DotSchemaConfiguration Config, string? Schemas = null);

public sealed record ExecuteSqlRequest(
    DotSchemaConfiguration Config,
    string? Sql = null,
    string? SqlFile = null,
    string? Delimiter = null);

public sealed record SnapshotRequest(
    DotSchemaConfiguration Config,
    string? Format = "json",
    string? Schemas = null);

public sealed record DiffRequest(
    DotSchemaConfiguration Config,
    string? DiffTypes = null,
    string? Format = "text");

public sealed record DiffChangeLogRequest(
    DotSchemaConfiguration Config,
    string OutputChangeLogFile,
    string? DiffTypes = null,
    string? Author = null);

public sealed record GenerateChangeLogRequest(
    DotSchemaConfiguration Config,
    string OutputChangeLogFile,
    string? DiffTypes = null,
    string? Author = null);

public sealed record DbDocRequest(
    DotSchemaConfiguration Config,
    string OutputDirectory);

public sealed record ChecksRunRequest(
    DotSchemaConfiguration Config,
    string? ChecksScope = null,
    string? Format = "text");

public sealed record FlowRequest(
    DotSchemaConfiguration Config,
    string FlowFile);

public sealed record ConvertChangeLogRequest(
    DotSchemaConfiguration Config,
    string SourceChangeLogFile,
    string TargetChangeLogFile,
    string? TargetFormat = null);

// ─── Results (All AOT-JSON Serializable via DotSchemaJsonContext) ─────────────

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

public interface IDotSchemaService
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
    Task<ValidationResult> ValidateAsync(DotSchemaConfiguration config, CancellationToken ct = default);
    Task<StatusResult> StatusAsync(StatusRequest request, CancellationToken ct = default);
    Task<UnexpectedChangeSetsResult> UnexpectedChangeSetsAsync(StatusRequest request, CancellationToken ct = default);
    Task<HistoryResult> HistoryAsync(DotSchemaConfiguration config, CancellationToken ct = default);
    Task<CalculateChecksumResult> CalculateChecksumAsync(CalculateChecksumRequest request, CancellationToken ct = default);
    Task<OperationResult> ClearChecksumsAsync(DotSchemaConfiguration config, CancellationToken ct = default);
    Task<UpdateResult> ChangeLogSyncAsync(UpdateRequest request, CancellationToken ct = default);
    Task<SqlOutputResult> ChangeLogSyncSqlAsync(UpdateRequest request, CancellationToken ct = default);
    Task<UpdateResult> ChangeLogSyncCountAsync(UpdateCountRequest request, CancellationToken ct = default);
    Task<SqlOutputResult> ChangeLogSyncCountSqlAsync(UpdateCountRequest request, CancellationToken ct = default);
    Task<UpdateResult> ChangeLogSyncToTagAsync(UpdateToTagRequest request, CancellationToken ct = default);
    Task<SqlOutputResult> ChangeLogSyncToTagSqlAsync(UpdateToTagRequest request, CancellationToken ct = default);
    Task<UpdateResult> MarkNextChangeSetRanAsync(DotSchemaConfiguration config, CancellationToken ct = default);
    Task<SqlOutputResult> MarkNextChangeSetRanSqlAsync(DotSchemaConfiguration config, CancellationToken ct = default);
    Task<OperationResult> TagAsync(TagRequest request, CancellationToken ct = default);
    Task<TagExistsResult> TagExistsAsync(TagRequest request, CancellationToken ct = default);
    Task<LocksResult> ListLocksAsync(DotSchemaConfiguration config, CancellationToken ct = default);
    Task<OperationResult> ReleaseLocksAsync(DotSchemaConfiguration config, CancellationToken ct = default);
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
