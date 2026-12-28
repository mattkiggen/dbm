using DotSchema.Core.Abstractions;
using DotSchema.Core.Model;
using DotSchema.Core.Snapshot;

namespace DotSchema.Cli.Tests;

internal sealed class FakeDotSchemaService : IDotSchemaService
{
    public string? LastMethod { get; private set; }
    public object? LastRequest { get; private set; }
    public Exception? ThrowOnCall { get; set; }

    public UpdateResult UpdateResponse { get; set; } = new(
        true,
        "dep-1",
        [new ChangeSetSummary("1", "alice", "db.xml", "create users", "9:abc", ExecType.Executed)],
        [],
        42,
        []);

    public RollbackResult RollbackResponse { get; set; } = new(
        true,
        [new ChangeSetSummary("1", "alice", "db.xml", "drop users", "9:abc", ExecType.Executed)],
        17,
        []);

    public SqlOutputResult SqlResponse { get; set; } = new(
        "CREATE TABLE users (id INT);\n",
        [new ChangeSetSummary("1", "alice", "db.xml")]);

    public ValidationResult ValidationResponse { get; set; } = new(true, [], []);

    public StatusResult StatusResponse { get; set; } = new(
        1,
        [new ChangeSetSummary("2", "bob", "db.xml", "add email")],
        "1 changeset(s) have not been applied.");

    public UnexpectedChangeSetsResult UnexpectedResponse { get; set; } = new(
        1,
        [new ChangeSetSummary("99", "ghost", "old.xml")]);

    public HistoryResult HistoryResponse { get; set; } = new(
    [
        new RanChangeSet
        {
            Id = "1",
            Author = "alice",
            FileName = "db.xml",
            DateExecuted = new DateTimeOffset(2026, 1, 10, 12, 0, 0, TimeSpan.Zero),
            OrderExecuted = 1,
            ExecType = ExecType.Executed,
            DeploymentId = "dep-1",
            Tag = "v1.0"
        }
    ]);

    public CalculateChecksumResult ChecksumResponse { get; set; } = new("db.xml::1::alice", "9:0123456789abcdef0123456789abcdef");

    public OperationResult OperationResponse { get; set; } = new(true, "Done.");

    public TagExistsResult TagExistsResponse { get; set; } = new("v1.0", true);

    public LocksResult LocksResponse { get; set; } = new(
    [
        new DatabaseChangeLogLock
        {
            Id = 1,
            Locked = true,
            LockGranted = new DateTimeOffset(2026, 1, 10, 12, 0, 0, TimeSpan.Zero),
            LockedBy = "host-1"
        }
    ]);

    public ExecuteSqlResult ExecuteSqlResponse { get; set; } = new(true, 2, ["ok"]);

    public SnapshotResult SnapshotResponse { get; set; } = new(
        new DatabaseSnapshot { DatabaseProductName = "SQLite", DatabaseProductVersion = "3.46", DialectName = "sqlite" },
        "snapshot-text");

    public DiffResult DiffResponse { get; set; } = new()
    {
        ReferenceDatabase = "ref",
        TargetDatabase = "target",
        Changes =
        [
            new DiffObjectChange
            {
                ObjectType = "table",
                ObjectName = "users",
                SchemaName = "public",
                Kind = DiffChangeKind.Missing
            }
        ]
    };

    public ChangeLogGenerationResult GenerationResponse { get; set; } = new("out.xml", "xml", 3, "<databaseChangeLog/>");

    public DbDocResult DbDocResponse { get; set; } = new("docs", ["index.html"]);

    public ChecksListResult ChecksListResponse { get; set; } = new(
    [
        new PolicyCheckDefinition("ShortNameCheck", "Short Name", "INFO", "changelog", "Ensures something")
    ]);

    public ChecksRunResult ChecksRunResponse { get; set; } = new(
        true,
        5,
        []);

    public FlowResult FlowResponse { get; set; } = new(
        true,
        [new FlowActionOutcome("stage1", "liquibase", "update", true, "ok")]);

    private T Record<T>(string method, object? request, T response)
    {
        LastMethod = method;
        LastRequest = request;
        if (ThrowOnCall is not null)
        {
            throw ThrowOnCall;
        }
        return response;
    }

    public Task<UpdateResult> UpdateAsync(UpdateRequest request, CancellationToken ct = default)
        => Task.FromResult(Record(nameof(UpdateAsync), request, UpdateResponse));

    public Task<SqlOutputResult> UpdateSqlAsync(UpdateRequest request, CancellationToken ct = default)
        => Task.FromResult(Record(nameof(UpdateSqlAsync), request, SqlResponse));

    public Task<UpdateResult> UpdateCountAsync(UpdateCountRequest request, CancellationToken ct = default)
        => Task.FromResult(Record(nameof(UpdateCountAsync), request, UpdateResponse));

    public Task<SqlOutputResult> UpdateCountSqlAsync(UpdateCountRequest request, CancellationToken ct = default)
        => Task.FromResult(Record(nameof(UpdateCountSqlAsync), request, SqlResponse));

    public Task<UpdateResult> UpdateToTagAsync(UpdateToTagRequest request, CancellationToken ct = default)
        => Task.FromResult(Record(nameof(UpdateToTagAsync), request, UpdateResponse));

    public Task<SqlOutputResult> UpdateToTagSqlAsync(UpdateToTagRequest request, CancellationToken ct = default)
        => Task.FromResult(Record(nameof(UpdateToTagSqlAsync), request, SqlResponse));

    public Task<UpdateResult> UpdateOneChangeSetAsync(UpdateOneChangeSetRequest request, CancellationToken ct = default)
        => Task.FromResult(Record(nameof(UpdateOneChangeSetAsync), request, UpdateResponse));

    public Task<SqlOutputResult> UpdateOneChangeSetSqlAsync(UpdateOneChangeSetRequest request, CancellationToken ct = default)
        => Task.FromResult(Record(nameof(UpdateOneChangeSetSqlAsync), request, SqlResponse));

    public Task<UpdateResult> UpdateTestingRollbackAsync(UpdateRequest request, CancellationToken ct = default)
        => Task.FromResult(Record(nameof(UpdateTestingRollbackAsync), request, UpdateResponse));

    public Task<RollbackResult> RollbackAsync(RollbackToTagRequest request, CancellationToken ct = default)
        => Task.FromResult(Record(nameof(RollbackAsync), request, RollbackResponse));

    public Task<SqlOutputResult> RollbackSqlAsync(RollbackToTagRequest request, CancellationToken ct = default)
        => Task.FromResult(Record(nameof(RollbackSqlAsync), request, SqlResponse));

    public Task<RollbackResult> RollbackCountAsync(RollbackCountRequest request, CancellationToken ct = default)
        => Task.FromResult(Record(nameof(RollbackCountAsync), request, RollbackResponse));

    public Task<SqlOutputResult> RollbackCountSqlAsync(RollbackCountRequest request, CancellationToken ct = default)
        => Task.FromResult(Record(nameof(RollbackCountSqlAsync), request, SqlResponse));

    public Task<RollbackResult> RollbackToDateAsync(RollbackToDateRequest request, CancellationToken ct = default)
        => Task.FromResult(Record(nameof(RollbackToDateAsync), request, RollbackResponse));

    public Task<SqlOutputResult> RollbackToDateSqlAsync(RollbackToDateRequest request, CancellationToken ct = default)
        => Task.FromResult(Record(nameof(RollbackToDateSqlAsync), request, SqlResponse));

    public Task<RollbackResult> RollbackOneChangeSetAsync(RollbackOneChangeSetRequest request, CancellationToken ct = default)
        => Task.FromResult(Record(nameof(RollbackOneChangeSetAsync), request, RollbackResponse));

    public Task<SqlOutputResult> RollbackOneChangeSetSqlAsync(RollbackOneChangeSetRequest request, CancellationToken ct = default)
        => Task.FromResult(Record(nameof(RollbackOneChangeSetSqlAsync), request, SqlResponse));

    public Task<RollbackResult> RollbackOneUpdateAsync(RollbackOneUpdateRequest request, CancellationToken ct = default)
        => Task.FromResult(Record(nameof(RollbackOneUpdateAsync), request, RollbackResponse));

    public Task<SqlOutputResult> RollbackOneUpdateSqlAsync(RollbackOneUpdateRequest request, CancellationToken ct = default)
        => Task.FromResult(Record(nameof(RollbackOneUpdateSqlAsync), request, SqlResponse));

    public Task<SqlOutputResult> FutureRollbackSqlAsync(FutureRollbackRequest request, CancellationToken ct = default)
        => Task.FromResult(Record(nameof(FutureRollbackSqlAsync), request, SqlResponse));

    public Task<SqlOutputResult> FutureRollbackCountSqlAsync(FutureRollbackCountRequest request, CancellationToken ct = default)
        => Task.FromResult(Record(nameof(FutureRollbackCountSqlAsync), request, SqlResponse));

    public Task<SqlOutputResult> FutureRollbackFromTagSqlAsync(FutureRollbackFromTagRequest request, CancellationToken ct = default)
        => Task.FromResult(Record(nameof(FutureRollbackFromTagSqlAsync), request, SqlResponse));

    public Task<ValidationResult> ValidateAsync(DotSchemaConfiguration config, CancellationToken ct = default)
        => Task.FromResult(Record(nameof(ValidateAsync), config, ValidationResponse));

    public Task<StatusResult> StatusAsync(StatusRequest request, CancellationToken ct = default)
        => Task.FromResult(Record(nameof(StatusAsync), request, StatusResponse));

    public Task<UnexpectedChangeSetsResult> UnexpectedChangeSetsAsync(StatusRequest request, CancellationToken ct = default)
        => Task.FromResult(Record(nameof(UnexpectedChangeSetsAsync), request, UnexpectedResponse));

    public Task<HistoryResult> HistoryAsync(DotSchemaConfiguration config, CancellationToken ct = default)
        => Task.FromResult(Record(nameof(HistoryAsync), config, HistoryResponse));

    public Task<CalculateChecksumResult> CalculateChecksumAsync(CalculateChecksumRequest request, CancellationToken ct = default)
        => Task.FromResult(Record(nameof(CalculateChecksumAsync), request, ChecksumResponse));

    public Task<OperationResult> ClearChecksumsAsync(DotSchemaConfiguration config, CancellationToken ct = default)
        => Task.FromResult(Record(nameof(ClearChecksumsAsync), config, OperationResponse));

    public Task<UpdateResult> ChangeLogSyncAsync(UpdateRequest request, CancellationToken ct = default)
        => Task.FromResult(Record(nameof(ChangeLogSyncAsync), request, UpdateResponse));

    public Task<SqlOutputResult> ChangeLogSyncSqlAsync(UpdateRequest request, CancellationToken ct = default)
        => Task.FromResult(Record(nameof(ChangeLogSyncSqlAsync), request, SqlResponse));

    public Task<UpdateResult> ChangeLogSyncCountAsync(UpdateCountRequest request, CancellationToken ct = default)
        => Task.FromResult(Record(nameof(ChangeLogSyncCountAsync), request, UpdateResponse));

    public Task<SqlOutputResult> ChangeLogSyncCountSqlAsync(UpdateCountRequest request, CancellationToken ct = default)
        => Task.FromResult(Record(nameof(ChangeLogSyncCountSqlAsync), request, SqlResponse));

    public Task<UpdateResult> ChangeLogSyncToTagAsync(UpdateToTagRequest request, CancellationToken ct = default)
        => Task.FromResult(Record(nameof(ChangeLogSyncToTagAsync), request, UpdateResponse));

    public Task<SqlOutputResult> ChangeLogSyncToTagSqlAsync(UpdateToTagRequest request, CancellationToken ct = default)
        => Task.FromResult(Record(nameof(ChangeLogSyncToTagSqlAsync), request, SqlResponse));

    public Task<UpdateResult> MarkNextChangeSetRanAsync(DotSchemaConfiguration config, CancellationToken ct = default)
        => Task.FromResult(Record(nameof(MarkNextChangeSetRanAsync), config, UpdateResponse));

    public Task<SqlOutputResult> MarkNextChangeSetRanSqlAsync(DotSchemaConfiguration config, CancellationToken ct = default)
        => Task.FromResult(Record(nameof(MarkNextChangeSetRanSqlAsync), config, SqlResponse));

    public Task<OperationResult> TagAsync(TagRequest request, CancellationToken ct = default)
        => Task.FromResult(Record(nameof(TagAsync), request, OperationResponse));

    public Task<TagExistsResult> TagExistsAsync(TagRequest request, CancellationToken ct = default)
        => Task.FromResult(Record(nameof(TagExistsAsync), request, TagExistsResponse));

    public Task<LocksResult> ListLocksAsync(DotSchemaConfiguration config, CancellationToken ct = default)
        => Task.FromResult(Record(nameof(ListLocksAsync), config, LocksResponse));

    public Task<OperationResult> ReleaseLocksAsync(DotSchemaConfiguration config, CancellationToken ct = default)
        => Task.FromResult(Record(nameof(ReleaseLocksAsync), config, OperationResponse));

    public Task<OperationResult> DropAllAsync(DropAllRequest request, CancellationToken ct = default)
        => Task.FromResult(Record(nameof(DropAllAsync), request, OperationResponse));

    public Task<ExecuteSqlResult> ExecuteSqlAsync(ExecuteSqlRequest request, CancellationToken ct = default)
        => Task.FromResult(Record(nameof(ExecuteSqlAsync), request, ExecuteSqlResponse));

    public Task<SnapshotResult> SnapshotAsync(SnapshotRequest request, CancellationToken ct = default)
        => Task.FromResult(Record(nameof(SnapshotAsync), request, SnapshotResponse));

    public Task<SnapshotResult> SnapshotReferenceAsync(SnapshotRequest request, CancellationToken ct = default)
        => Task.FromResult(Record(nameof(SnapshotReferenceAsync), request, SnapshotResponse));

    public Task<DiffResult> DiffAsync(DiffRequest request, CancellationToken ct = default)
        => Task.FromResult(Record(nameof(DiffAsync), request, DiffResponse));

    public Task<ChangeLogGenerationResult> DiffChangeLogAsync(DiffChangeLogRequest request, CancellationToken ct = default)
        => Task.FromResult(Record(nameof(DiffChangeLogAsync), request, GenerationResponse));

    public Task<ChangeLogGenerationResult> GenerateChangeLogAsync(GenerateChangeLogRequest request, CancellationToken ct = default)
        => Task.FromResult(Record(nameof(GenerateChangeLogAsync), request, GenerationResponse));

    public Task<DbDocResult> DbDocAsync(DbDocRequest request, CancellationToken ct = default)
        => Task.FromResult(Record(nameof(DbDocAsync), request, DbDocResponse));

    public Task<ChecksRunResult> ChecksRunAsync(ChecksRunRequest request, CancellationToken ct = default)
        => Task.FromResult(Record(nameof(ChecksRunAsync), request, ChecksRunResponse));

    public Task<ChecksListResult> ChecksShowAsync(CancellationToken ct = default)
        => Task.FromResult(Record(nameof(ChecksShowAsync), null, ChecksListResponse));

    public Task<FlowResult> FlowAsync(FlowRequest request, CancellationToken ct = default)
        => Task.FromResult(Record(nameof(FlowAsync), request, FlowResponse));

    public Task<ValidationResult> FlowValidateAsync(FlowRequest request, CancellationToken ct = default)
        => Task.FromResult(Record(nameof(FlowValidateAsync), request, ValidationResponse));

    public Task<ChangeLogGenerationResult> ConvertChangeLogAsync(ConvertChangeLogRequest request, CancellationToken ct = default)
        => Task.FromResult(Record(nameof(ConvertChangeLogAsync), request, GenerationResponse));
}
