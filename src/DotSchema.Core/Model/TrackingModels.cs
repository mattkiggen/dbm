namespace DotSchema.Core.Model;

/// <summary>
/// Represents a single row in the <c>DATABASECHANGELOG</c> tracking table.
/// </summary>
public sealed record RanChangeSet
{
    public required string Id { get; init; }
    public required string Author { get; init; }
    public required string FileName { get; init; }
    public DateTimeOffset DateExecuted { get; init; }
    public int OrderExecuted { get; init; }
    public ExecType ExecType { get; init; }
    public string? Md5Sum { get; init; }
    public string? Description { get; init; }
    public string? Comments { get; init; }
    public string? Tag { get; init; }
    public string? LiquibaseVersion { get; init; }
    public string? Contexts { get; init; }
    public string? Labels { get; init; }
    public string? DeploymentId { get; init; }

    public string Key => $"{FileName}::{Id}::{Author}";
}

/// <summary>
/// Represents a row in the <c>DATABASECHANGELOGLOCK</c> table.
/// </summary>
public sealed record DatabaseChangeLogLock
{
    public int Id { get; init; } = 1;
    public bool Locked { get; init; }
    public DateTimeOffset? LockGranted { get; init; }
    public string? LockedBy { get; init; }
}
