namespace DotSchema.Core.Abstractions;

public sealed record DotSchemaConfiguration
{
    public string? Url { get; init; }
    public string? Username { get; init; }
    public string? Password { get; init; }
    public string? Dialect { get; init; }
    public string? ChangeLogFile { get; init; }
    public string? DefaultSchemaName { get; init; }
    public string? DefaultCatalogName { get; init; }
    public string? LiquibaseSchemaName { get; init; }
    public string? LiquibaseCatalogName { get; init; }
    public string ChangeLogTableName { get; init; } = "DATABASECHANGELOG";
    public string ChangeLogLockTableName { get; init; } = "DATABASECHANGELOGLOCK";
    public string? Contexts { get; init; }
    public string? LabelFilter { get; init; }
    public string? ReferenceUrl { get; init; }
    public string? ReferenceUsername { get; init; }
    public string? ReferencePassword { get; init; }
    public string? ReferenceDialect { get; init; }
    public string? ReferenceDefaultSchemaName { get; init; }
    public string? OutputFile { get; init; }
    public string? SearchPath { get; init; }
    public string? DefaultsFile { get; init; }
    public int LockWaitTimeSeconds { get; init; } = 300;
    public int LockPollRateSeconds { get; init; } = 1;
    public bool Strict { get; init; }
    public bool DryRun { get; init; }
    public IReadOnlyDictionary<string, string> ChangeLogProperties { get; init; } = new Dictionary<string, string>(StringComparer.Ordinal);
}
