namespace DotSchema.Core.Model;

public sealed record FlowFile
{
    public string? FilePath { get; init; }
    public IReadOnlyDictionary<string, string> GlobalArgs { get; init; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    public IReadOnlyList<FlowStage> Stages { get; init; } = [];
    public FlowStage? EndStage { get; init; }
}

public sealed record FlowStage
{
    public required string Name { get; init; }
    public IReadOnlyList<FlowAction> Actions { get; init; } = [];
}

public sealed record FlowAction
{
    public required string Type { get; init; }
    public string? Command { get; init; }
    public IReadOnlyDictionary<string, string> CmdArgs { get; init; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    public IReadOnlyDictionary<string, string> GlobalArgs { get; init; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    public string? IfCondition { get; init; }
}
