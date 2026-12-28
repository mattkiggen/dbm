using DotSchema.Core.Checksum;

namespace DotSchema.Core.Changes;

public sealed record CreateTableChange : ChangeBase
{
    public string? CatalogName { get; init; }
    public string? SchemaName { get; init; }
    public required string TableName { get; init; }
    public string? Tablespace { get; init; }
    public string? Remarks { get; init; }
    public bool? IfNotExists { get; init; }
    public string? TableType { get; init; }
    public IReadOnlyList<ColumnConfig> Columns { get; init; } = [];

    public override string ChangeName => "createTable";
    public override string Description => $"createTable tableName={TableName}";

    public override void WriteCanonical(CanonicalWriter writer)
    {
        writer.BeginObject(ChangeName);
        writer.Field("catalogName", CatalogName);
        writer.Field("columns", Columns, static (w, c) => c.WriteCanonical(w));
        writer.Field("ifNotExists", IfNotExists);
        writer.Field("remarks", Remarks);
        writer.Field("schemaName", SchemaName);
        writer.Field("tableName", TableName);
        writer.Field("tablespace", Tablespace);
        writer.Field("tableType", TableType);
        writer.EndObject();
    }
}

public sealed record DropTableChange : ChangeBase
{
    public string? CatalogName { get; init; }
    public string? SchemaName { get; init; }
    public required string TableName { get; init; }
    public bool? CascadeConstraints { get; init; }

    public override string ChangeName => "dropTable";
    public override string Description => $"dropTable tableName={TableName}";

    public override void WriteCanonical(CanonicalWriter writer)
    {
        writer.BeginObject(ChangeName);
        writer.Field("cascadeConstraints", CascadeConstraints);
        writer.Field("catalogName", CatalogName);
        writer.Field("schemaName", SchemaName);
        writer.Field("tableName", TableName);
        writer.EndObject();
    }
}

public sealed record RenameTableChange : ChangeBase
{
    public string? CatalogName { get; init; }
    public string? SchemaName { get; init; }
    public required string OldTableName { get; init; }
    public required string NewTableName { get; init; }

    public override string ChangeName => "renameTable";
    public override string Description => $"renameTable newTableName={NewTableName}, oldTableName={OldTableName}";

    public override void WriteCanonical(CanonicalWriter writer)
    {
        writer.BeginObject(ChangeName);
        writer.Field("catalogName", CatalogName);
        writer.Field("newTableName", NewTableName);
        writer.Field("oldTableName", OldTableName);
        writer.Field("schemaName", SchemaName);
        writer.EndObject();
    }
}

public sealed record SetTableRemarksChange : ChangeBase
{
    public string? CatalogName { get; init; }
    public string? SchemaName { get; init; }
    public required string TableName { get; init; }
    public string? Remarks { get; init; }

    public override string ChangeName => "setTableRemarks";
    public override string Description => $"setTableRemarks tableName={TableName}";

    public override void WriteCanonical(CanonicalWriter writer)
    {
        writer.BeginObject(ChangeName);
        writer.Field("catalogName", CatalogName);
        writer.Field("remarks", Remarks);
        writer.Field("schemaName", SchemaName);
        writer.Field("tableName", TableName);
        writer.EndObject();
    }
}
