namespace DotSchema.Core.Snapshot;

public sealed record DatabaseSnapshot
{
    public string DatabaseProductName { get; init; } = string.Empty;
    public string DatabaseProductVersion { get; init; } = string.Empty;
    public string DialectName { get; init; } = string.Empty;
    public string? DefaultSchemaName { get; init; }
    public DateTimeOffset CapturedAtUtc { get; init; } = DateTimeOffset.UtcNow;
    public IReadOnlyList<SchemaSnapshot> Schemas { get; init; } = [];
}

public sealed record SchemaSnapshot
{
    public required string Name { get; init; }
    public string? CatalogName { get; init; }
    public IReadOnlyList<TableSnapshot> Tables { get; init; } = [];
    public IReadOnlyList<ViewSnapshot> Views { get; init; } = [];
    public IReadOnlyList<SequenceSnapshot> Sequences { get; init; } = [];
}

public sealed record TableSnapshot
{
    public required string Name { get; init; }
    public string? SchemaName { get; init; }
    public string? Remarks { get; init; }
    public IReadOnlyList<ColumnSnapshot> Columns { get; init; } = [];
    public PrimaryKeySnapshot? PrimaryKey { get; init; }
    public IReadOnlyList<ForeignKeySnapshot> ForeignKeys { get; init; } = [];
    public IReadOnlyList<UniqueConstraintSnapshot> UniqueConstraints { get; init; } = [];
    public IReadOnlyList<CheckConstraintSnapshot> CheckConstraints { get; init; } = [];
    public IReadOnlyList<IndexSnapshot> Indexes { get; init; } = [];
}

public sealed record ColumnSnapshot
{
    public required string Name { get; init; }
    public required string DataType { get; init; }
    public bool Nullable { get; init; } = true;
    public string? DefaultValue { get; init; }
    public bool AutoIncrement { get; init; }
    public string? Remarks { get; init; }
    public int OrdinalPosition { get; init; }
}

public sealed record PrimaryKeySnapshot
{
    public string? Name { get; init; }
    public required string TableName { get; init; }
    public IReadOnlyList<string> ColumnNames { get; init; } = [];
}

public sealed record ForeignKeySnapshot
{
    public required string Name { get; init; }
    public required string BaseTableName { get; init; }
    public IReadOnlyList<string> BaseColumnNames { get; init; } = [];
    public string? ReferencedTableSchema { get; init; }
    public required string ReferencedTableName { get; init; }
    public IReadOnlyList<string> ReferencedColumnNames { get; init; } = [];
    public string? OnDelete { get; init; }
    public string? OnUpdate { get; init; }
}

public sealed record UniqueConstraintSnapshot
{
    public required string Name { get; init; }
    public required string TableName { get; init; }
    public IReadOnlyList<string> ColumnNames { get; init; } = [];
}

public sealed record CheckConstraintSnapshot
{
    public required string Name { get; init; }
    public required string TableName { get; init; }
    public required string Expression { get; init; }
}

public sealed record IndexSnapshot
{
    public required string Name { get; init; }
    public required string TableName { get; init; }
    public bool Unique { get; init; }
    public IReadOnlyList<string> ColumnNames { get; init; } = [];
}

public sealed record ViewSnapshot
{
    public required string Name { get; init; }
    public string? SchemaName { get; init; }
    public string? Definition { get; init; }
    public string? Remarks { get; init; }
}

public sealed record SequenceSnapshot
{
    public required string Name { get; init; }
    public string? SchemaName { get; init; }
    public long? StartValue { get; init; }
    public long? IncrementBy { get; init; }
    public long? MinValue { get; init; }
    public long? MaxValue { get; init; }
    public bool? Cycle { get; init; }
    public long? CacheSize { get; init; }
}
