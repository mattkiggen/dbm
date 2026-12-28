using System.Text.Json.Serialization;
using DotSchema.Core.Abstractions;
using DotSchema.Core.Model;
using DotSchema.Core.Snapshot;

namespace DotSchema.Core.Serialization;

[JsonSourceGenerationOptions(
    WriteIndented = true,
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    UseStringEnumConverter = true)]
[JsonSerializable(typeof(DatabaseSnapshot))]
[JsonSerializable(typeof(SchemaSnapshot))]
[JsonSerializable(typeof(TableSnapshot))]
[JsonSerializable(typeof(ColumnSnapshot))]
[JsonSerializable(typeof(PrimaryKeySnapshot))]
[JsonSerializable(typeof(ForeignKeySnapshot))]
[JsonSerializable(typeof(UniqueConstraintSnapshot))]
[JsonSerializable(typeof(CheckConstraintSnapshot))]
[JsonSerializable(typeof(IndexSnapshot))]
[JsonSerializable(typeof(ViewSnapshot))]
[JsonSerializable(typeof(SequenceSnapshot))]
[JsonSerializable(typeof(DiffResult))]
[JsonSerializable(typeof(DiffObjectChange))]
[JsonSerializable(typeof(RanChangeSet))]
[JsonSerializable(typeof(DatabaseChangeLogLock))]
[JsonSerializable(typeof(ChangeSetSummary))]
[JsonSerializable(typeof(UpdateResult))]
[JsonSerializable(typeof(RollbackResult))]
[JsonSerializable(typeof(SqlOutputResult))]
[JsonSerializable(typeof(ValidationResult))]
[JsonSerializable(typeof(StatusResult))]
[JsonSerializable(typeof(UnexpectedChangeSetsResult))]
[JsonSerializable(typeof(HistoryResult))]
[JsonSerializable(typeof(CalculateChecksumResult))]
[JsonSerializable(typeof(OperationResult))]
[JsonSerializable(typeof(TagExistsResult))]
[JsonSerializable(typeof(LocksResult))]
[JsonSerializable(typeof(ExecuteSqlResult))]
[JsonSerializable(typeof(SnapshotResult))]
[JsonSerializable(typeof(ChangeLogGenerationResult))]
[JsonSerializable(typeof(DbDocResult))]
[JsonSerializable(typeof(PolicyCheckDefinition))]
[JsonSerializable(typeof(PolicyCheckFinding))]
[JsonSerializable(typeof(ChecksListResult))]
[JsonSerializable(typeof(ChecksRunResult))]
[JsonSerializable(typeof(FlowActionOutcome))]
[JsonSerializable(typeof(FlowResult))]
public sealed partial class DotSchemaJsonContext : JsonSerializerContext
{
}
