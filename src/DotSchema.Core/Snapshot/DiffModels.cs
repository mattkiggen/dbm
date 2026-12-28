using System.Text.Json.Serialization;
using DotSchema.Core.Changes;

namespace DotSchema.Core.Snapshot;

[Flags]
public enum DiffTypes
{
    None = 0,
    Tables = 1 << 0,
    Columns = 1 << 1,
    PrimaryKeys = 1 << 2,
    ForeignKeys = 1 << 3,
    UniqueConstraints = 1 << 4,
    CheckConstraints = 1 << 5,
    Indexes = 1 << 6,
    Views = 1 << 7,
    Sequences = 1 << 8,
    Data = 1 << 9,
    AllSchema = Tables | Columns | PrimaryKeys | ForeignKeys | UniqueConstraints | CheckConstraints | Indexes | Views | Sequences,
    All = AllSchema | Data
}

public static class DiffTypesParser
{
    public static DiffTypes Parse(string? diffTypesCsv)
    {
        if (string.IsNullOrWhiteSpace(diffTypesCsv))
        {
            return DiffTypes.AllSchema;
        }

        var result = DiffTypes.None;
        foreach (var raw in diffTypesCsv.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            result |= raw.ToLowerInvariant().Replace("_", "", StringComparison.Ordinal) switch
            {
                "tables" or "table" => DiffTypes.Tables,
                "columns" or "column" => DiffTypes.Columns,
                "primarykeys" or "primarykey" => DiffTypes.PrimaryKeys,
                "foreignkeys" or "foreignkey" => DiffTypes.ForeignKeys,
                "uniqueconstraints" or "uniqueconstraint" => DiffTypes.UniqueConstraints,
                "checkconstraints" or "checkconstraint" => DiffTypes.CheckConstraints,
                "indexes" or "index" => DiffTypes.Indexes,
                "views" or "view" => DiffTypes.Views,
                "sequences" or "sequence" => DiffTypes.Sequences,
                "data" => DiffTypes.Data,
                "all" => DiffTypes.All,
                _ => DiffTypes.None
            };
        }

        return result == DiffTypes.None ? DiffTypes.AllSchema : result;
    }
}

public enum DiffChangeKind
{
    Missing,
    Unexpected,
    Changed
}

public sealed record DiffObjectChange
{
    public required string ObjectType { get; init; }
    public required string ObjectName { get; init; }
    public string? ParentName { get; init; }
    public string? SchemaName { get; init; }
    public DiffChangeKind Kind { get; init; }
    public IReadOnlyDictionary<string, string> Details { get; init; } = new Dictionary<string, string>(StringComparer.Ordinal);
}

public sealed record DiffResult
{
    public string ReferenceDatabase { get; init; } = string.Empty;
    public string TargetDatabase { get; init; } = string.Empty;
    public bool AreEqual => Changes.Count == 0;
    public IReadOnlyList<DiffObjectChange> Changes { get; init; } = [];

    [JsonIgnore]
    public IReadOnlyList<ChangeBase> GeneratedChanges { get; init; } = [];
}
