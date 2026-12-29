using Dbm.Core.Checksum;

namespace Dbm.Core.Changes;

public sealed record CreateIndexChange : ChangeBase
{
    public string? CatalogName { get; init; }
    public string? SchemaName { get; init; }
    public required string TableName { get; init; }
    public required string IndexName { get; init; }
    public string? Tablespace { get; init; }
    public bool? Unique { get; init; }
    public bool? Clustered { get; init; }
    public string? AssociatedWith { get; init; }
    public IReadOnlyList<ColumnConfig> Columns { get; init; } = [];

    public override string ChangeName => "createIndex";
    public override string Description => $"createIndex indexName={IndexName}, tableName={TableName}";

    public override void WriteCanonical(CanonicalWriter writer)
    {
        writer.BeginObject(ChangeName);
        writer.Field("catalogName", CatalogName);
        writer.Field("clustered", Clustered);
        writer.Field("columns", Columns, static (w, c) => c.WriteCanonical(w));
        writer.Field("indexName", IndexName);
        writer.Field("schemaName", SchemaName);
        writer.Field("tableName", TableName);
        writer.Field("tablespace", Tablespace);
        writer.Field("unique", Unique);
        writer.EndObject();
    }
}

public sealed record DropIndexChange : ChangeBase
{
    public string? CatalogName { get; init; }
    public string? SchemaName { get; init; }
    public string? TableName { get; init; }
    public required string IndexName { get; init; }
    public string? AssociatedWith { get; init; }

    public override string ChangeName => "dropIndex";
    public override string Description => $"dropIndex indexName={IndexName}";

    public override void WriteCanonical(CanonicalWriter writer)
    {
        writer.BeginObject(ChangeName);
        writer.Field("associatedWith", AssociatedWith);
        writer.Field("catalogName", CatalogName);
        writer.Field("indexName", IndexName);
        writer.Field("schemaName", SchemaName);
        writer.Field("tableName", TableName);
        writer.EndObject();
    }
}

public sealed record CreateViewChange : ChangeBase
{
    public string? CatalogName { get; init; }
    public string? SchemaName { get; init; }
    public required string ViewName { get; init; }
    public string? SelectQuery { get; init; }
    public bool? ReplaceIfExists { get; init; }
    public bool? FullDefinition { get; init; }
    public string? Path { get; init; }
    public bool? RelativeToChangelogFile { get; init; }
    public string? Encoding { get; init; }
    public string? Remarks { get; init; }

    public override string ChangeName => "createView";
    public override string Description => $"createView viewName={ViewName}";

    public override void WriteCanonical(CanonicalWriter writer)
    {
        writer.BeginObject(ChangeName);
        writer.Field("catalogName", CatalogName);
        writer.Field("encoding", Encoding);
        writer.Field("fullDefinition", FullDefinition);
        writer.Field("path", Path);
        writer.Field("relativeToChangelogFile", RelativeToChangelogFile);
        writer.Field("remarks", Remarks);
        writer.Field("replaceIfExists", ReplaceIfExists);
        writer.Field("schemaName", SchemaName);
        writer.FieldNormalizedSql("selectQuery", SelectQuery);
        writer.Field("viewName", ViewName);
        writer.EndObject();
    }

    internal void WriteCanonicalV9Object(CanonicalWriter writer)
    {
        writer.BeginObject(ChangeName);
        writer.Field("catalogName", CatalogName);
        writer.Field("fullDefinition", FullDefinition);
        writer.Field("remarks", Remarks);
        writer.Field("replaceIfExists", ReplaceIfExists);
        writer.Field("schemaName", SchemaName);
        writer.Field("viewName", ViewName);
        writer.EndObject();
    }
}

public sealed record DropViewChange : ChangeBase
{
    public string? CatalogName { get; init; }
    public string? SchemaName { get; init; }
    public required string ViewName { get; init; }
    public bool? IfExists { get; init; }

    public override string ChangeName => "dropView";
    public override string Description => $"dropView viewName={ViewName}";

    public override void WriteCanonical(CanonicalWriter writer)
    {
        writer.BeginObject(ChangeName);
        writer.Field("catalogName", CatalogName);
        writer.Field("ifExists", IfExists);
        writer.Field("schemaName", SchemaName);
        writer.Field("viewName", ViewName);
        writer.EndObject();
    }
}

public sealed record RenameViewChange : ChangeBase
{
    public string? CatalogName { get; init; }
    public string? SchemaName { get; init; }
    public required string OldViewName { get; init; }
    public required string NewViewName { get; init; }

    public override string ChangeName => "renameView";
    public override string Description => $"renameView newViewName={NewViewName}, oldViewName={OldViewName}";

    public override void WriteCanonical(CanonicalWriter writer)
    {
        writer.BeginObject(ChangeName);
        writer.Field("catalogName", CatalogName);
        writer.Field("newViewName", NewViewName);
        writer.Field("oldViewName", OldViewName);
        writer.Field("schemaName", SchemaName);
        writer.EndObject();
    }
}

public sealed record CreateSequenceChange : ChangeBase
{
    public string? CatalogName { get; init; }
    public string? SchemaName { get; init; }
    public required string SequenceName { get; init; }
    public long? StartValue { get; init; }
    public long? IncrementBy { get; init; }
    public long? MinValue { get; init; }
    public long? MaxValue { get; init; }
    public bool? Ordered { get; init; }
    public bool? Cycle { get; init; }
    public long? CacheSize { get; init; }
    public string? DataType { get; init; }

    public override string ChangeName => "createSequence";
    public override string Description => $"createSequence sequenceName={SequenceName}";

    public override void WriteCanonical(CanonicalWriter writer)
    {
        writer.BeginObject(ChangeName);
        writer.Field("cacheSize", CacheSize);
        writer.Field("catalogName", CatalogName);
        writer.Field("cycle", Cycle);
        writer.Field("dataType", DataType);
        writer.Field("incrementBy", IncrementBy);
        writer.Field("maxValue", MaxValue);
        writer.Field("minValue", MinValue);
        writer.Field("ordered", Ordered);
        writer.Field("schemaName", SchemaName);
        writer.Field("sequenceName", SequenceName);
        writer.Field("startValue", StartValue);
        writer.EndObject();
    }
}

public sealed record DropSequenceChange : ChangeBase
{
    public string? CatalogName { get; init; }
    public string? SchemaName { get; init; }
    public required string SequenceName { get; init; }

    public override string ChangeName => "dropSequence";
    public override string Description => $"dropSequence sequenceName={SequenceName}";

    public override void WriteCanonical(CanonicalWriter writer)
    {
        writer.BeginObject(ChangeName);
        writer.Field("catalogName", CatalogName);
        writer.Field("schemaName", SchemaName);
        writer.Field("sequenceName", SequenceName);
        writer.EndObject();
    }
}

public sealed record AlterSequenceChange : ChangeBase
{
    public string? CatalogName { get; init; }
    public string? SchemaName { get; init; }
    public required string SequenceName { get; init; }
    public long? IncrementBy { get; init; }
    public long? MinValue { get; init; }
    public long? MaxValue { get; init; }
    public bool? Ordered { get; init; }
    public bool? Cycle { get; init; }
    public long? CacheSize { get; init; }
    public long? RestartWith { get; init; }

    public override string ChangeName => "alterSequence";
    public override string Description => $"alterSequence sequenceName={SequenceName}";

    public override void WriteCanonical(CanonicalWriter writer)
    {
        writer.BeginObject(ChangeName);
        writer.Field("cacheSize", CacheSize);
        writer.Field("catalogName", CatalogName);
        writer.Field("cycle", Cycle);
        writer.Field("incrementBy", IncrementBy);
        writer.Field("maxValue", MaxValue);
        writer.Field("minValue", MinValue);
        writer.Field("ordered", Ordered);
        writer.Field("restartWith", RestartWith);
        writer.Field("schemaName", SchemaName);
        writer.Field("sequenceName", SequenceName);
        writer.EndObject();
    }
}

public sealed record RenameSequenceChange : ChangeBase
{
    public string? CatalogName { get; init; }
    public string? SchemaName { get; init; }
    public required string OldSequenceName { get; init; }
    public required string NewSequenceName { get; init; }

    public override string ChangeName => "renameSequence";
    public override string Description => $"renameSequence newSequenceName={NewSequenceName}, oldSequenceName={OldSequenceName}";

    public override void WriteCanonical(CanonicalWriter writer)
    {
        writer.BeginObject(ChangeName);
        writer.Field("catalogName", CatalogName);
        writer.Field("newSequenceName", NewSequenceName);
        writer.Field("oldSequenceName", OldSequenceName);
        writer.Field("schemaName", SchemaName);
        writer.EndObject();
    }
}
