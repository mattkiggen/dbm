using DotSchema.Core.Abstractions;

namespace DotSchema.Cli;

public sealed record CliOptions
{
    public string? RawCommand { get; init; }
    public string? CanonicalCommand { get; init; }
    public string? SubCommand { get; init; }
    public bool ShowHelp { get; init; }
    public bool ShowVersion { get; init; }
    public DotSchemaConfiguration Configuration { get; init; } = new();

    public int? Count { get; init; }
    public string? Tag { get; init; }
    public string? Date { get; init; }
    public string? ChangeSetId { get; init; }
    public string? ChangeSetAuthor { get; init; }
    public string? ChangeSetPath { get; init; }
    public string? ChangeSetIdentifier { get; init; }
    public string? DeploymentId { get; init; }
    public bool Force { get; init; }
    public bool Verbose { get; init; }
    public string? Sql { get; init; }
    public string? SqlFile { get; init; }
    public string? Delimiter { get; init; }
    public string? Schemas { get; init; }
    public string? DiffTypes { get; init; }
    public string? Format { get; init; }
    public string? OutputDirectory { get; init; }
    public string? Author { get; init; }
    public string? FlowFile { get; init; }
    public string? ChecksScope { get; init; }
    public string? ChecksSettingsFile { get; init; }
    public string? LogLevel { get; init; }
    public string? LogFormat { get; init; }
    public string? SourceChangeLogFile { get; init; }
    public string? TargetChangeLogFile { get; init; }
    public string? TargetFormat { get; init; }
    public string? ProjectDir { get; init; }
    public IReadOnlyList<string> PositionalArgs { get; init; } = [];
}
