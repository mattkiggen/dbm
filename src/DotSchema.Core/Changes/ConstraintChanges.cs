using DotSchema.Core.Checksum;

namespace DotSchema.Core.Changes;

public sealed record AddPrimaryKeyChange : ChangeBase
{
    public string? CatalogName { get; init; }
    public string? SchemaName { get; init; }
    public required string TableName { get; init; }
    public required string ColumnNames { get; init; }
    public string? ConstraintName { get; init; }
    public string? Tablespace { get; init; }
    public bool? Clustered { get; init; }
    public string? ForIndexName { get; init; }
    public string? ForIndexSchemaName { get; init; }
    public string? ForIndexCatalogName { get; init; }
    public bool? Validate { get; init; }

    public override string ChangeName => "addPrimaryKey";
    public override string Description => $"addPrimaryKey columnNames={ColumnNames}, tableName={TableName}";

    public override void WriteCanonical(CanonicalWriter writer)
    {
        writer.BeginObject(ChangeName);
        writer.Field("catalogName", CatalogName);
        writer.Field("clustered", Clustered);
        writer.Field("columnNames", ColumnNames);
        writer.Field("constraintName", ConstraintName);
        writer.Field("forIndexCatalogName", ForIndexCatalogName);
        writer.Field("forIndexName", ForIndexName);
        writer.Field("forIndexSchemaName", ForIndexSchemaName);
        writer.Field("schemaName", SchemaName);
        writer.Field("tableName", TableName);
        writer.Field("tablespace", Tablespace);
        writer.Field("validate", Validate);
        writer.EndObject();
    }
}

public sealed record DropPrimaryKeyChange : ChangeBase
{
    public string? CatalogName { get; init; }
    public string? SchemaName { get; init; }
    public required string TableName { get; init; }
    public string? ConstraintName { get; init; }
    public bool? DropIndex { get; init; }

    public override string ChangeName => "dropPrimaryKey";
    public override string Description => $"dropPrimaryKey tableName={TableName}";

    public override void WriteCanonical(CanonicalWriter writer)
    {
        writer.BeginObject(ChangeName);
        writer.Field("catalogName", CatalogName);
        writer.Field("constraintName", ConstraintName);
        writer.Field("dropIndex", DropIndex);
        writer.Field("schemaName", SchemaName);
        writer.Field("tableName", TableName);
        writer.EndObject();
    }
}

public sealed record AddForeignKeyConstraintChange : ChangeBase
{
    public string? BaseTableCatalogName { get; init; }
    public string? BaseTableSchemaName { get; init; }
    public required string BaseTableName { get; init; }
    public required string BaseColumnNames { get; init; }
    public required string ConstraintName { get; init; }
    public string? ReferencedTableCatalogName { get; init; }
    public string? ReferencedTableSchemaName { get; init; }
    public required string ReferencedTableName { get; init; }
    public required string ReferencedColumnNames { get; init; }
    public bool? Deferrable { get; init; }
    public bool? InitiallyDeferred { get; init; }
    public string? OnDelete { get; init; }
    public string? OnUpdate { get; init; }
    public bool? Validate { get; init; }

    public override string ChangeName => "addForeignKeyConstraint";
    public override string Description => $"addForeignKeyConstraint baseTableName={BaseTableName}, constraintName={ConstraintName}, referencedTableName={ReferencedTableName}";

    public override void WriteCanonical(CanonicalWriter writer)
    {
        writer.BeginObject(ChangeName);
        writer.Field("baseColumnNames", BaseColumnNames);
        writer.Field("baseTableCatalogName", BaseTableCatalogName);
        writer.Field("baseTableName", BaseTableName);
        writer.Field("baseTableSchemaName", BaseTableSchemaName);
        writer.Field("constraintName", ConstraintName);
        writer.Field("deferrable", Deferrable);
        writer.Field("initiallyDeferred", InitiallyDeferred);
        writer.Field("onDelete", OnDelete);
        writer.Field("onUpdate", OnUpdate);
        writer.Field("referencedColumnNames", ReferencedColumnNames);
        writer.Field("referencedTableCatalogName", ReferencedTableCatalogName);
        writer.Field("referencedTableName", ReferencedTableName);
        writer.Field("referencedTableSchemaName", ReferencedTableSchemaName);
        writer.Field("validate", Validate);
        writer.EndObject();
    }
}

public sealed record DropForeignKeyConstraintChange : ChangeBase
{
    public string? BaseTableCatalogName { get; init; }
    public string? BaseTableSchemaName { get; init; }
    public required string BaseTableName { get; init; }
    public required string ConstraintName { get; init; }

    public override string ChangeName => "dropForeignKeyConstraint";
    public override string Description => $"dropForeignKeyConstraint baseTableName={BaseTableName}, constraintName={ConstraintName}";

    public override void WriteCanonical(CanonicalWriter writer)
    {
        writer.BeginObject(ChangeName);
        writer.Field("baseTableCatalogName", BaseTableCatalogName);
        writer.Field("baseTableName", BaseTableName);
        writer.Field("baseTableSchemaName", BaseTableSchemaName);
        writer.Field("constraintName", ConstraintName);
        writer.EndObject();
    }
}

public sealed record DropAllForeignKeyConstraintsChange : ChangeBase
{
    public string? BaseTableCatalogName { get; init; }
    public string? BaseTableSchemaName { get; init; }
    public required string BaseTableName { get; init; }

    public override string ChangeName => "dropAllForeignKeyConstraints";
    public override string Description => $"dropAllForeignKeyConstraints baseTableName={BaseTableName}";

    public override void WriteCanonical(CanonicalWriter writer)
    {
        writer.BeginObject(ChangeName);
        writer.Field("baseTableCatalogName", BaseTableCatalogName);
        writer.Field("baseTableName", BaseTableName);
        writer.Field("baseTableSchemaName", BaseTableSchemaName);
        writer.EndObject();
    }
}

public sealed record AddUniqueConstraintChange : ChangeBase
{
    public string? CatalogName { get; init; }
    public string? SchemaName { get; init; }
    public required string TableName { get; init; }
    public required string ColumnNames { get; init; }
    public string? ConstraintName { get; init; }
    public string? Tablespace { get; init; }
    public bool? Deferrable { get; init; }
    public bool? InitiallyDeferred { get; init; }
    public bool? Disabled { get; init; }
    public bool? Clustered { get; init; }
    public string? ForIndexName { get; init; }
    public string? ForIndexSchemaName { get; init; }
    public string? ForIndexCatalogName { get; init; }
    public bool? Validate { get; init; }

    public override string ChangeName => "addUniqueConstraint";
    public override string Description => $"addUniqueConstraint columnNames={ColumnNames}, tableName={TableName}";

    public override void WriteCanonical(CanonicalWriter writer)
    {
        writer.BeginObject(ChangeName);
        writer.Field("catalogName", CatalogName);
        writer.Field("clustered", Clustered);
        writer.Field("columnNames", ColumnNames);
        writer.Field("constraintName", ConstraintName);
        writer.Field("deferrable", Deferrable);
        writer.Field("disabled", Disabled);
        writer.Field("forIndexCatalogName", ForIndexCatalogName);
        writer.Field("forIndexName", ForIndexName);
        writer.Field("forIndexSchemaName", ForIndexSchemaName);
        writer.Field("initiallyDeferred", InitiallyDeferred);
        writer.Field("schemaName", SchemaName);
        writer.Field("tableName", TableName);
        writer.Field("tablespace", Tablespace);
        writer.Field("validate", Validate);
        writer.EndObject();
    }
}

public sealed record DropUniqueConstraintChange : ChangeBase
{
    public string? CatalogName { get; init; }
    public string? SchemaName { get; init; }
    public required string TableName { get; init; }
    public required string ConstraintName { get; init; }
    public string? UniqueColumns { get; init; }

    public override string ChangeName => "dropUniqueConstraint";
    public override string Description => $"dropUniqueConstraint constraintName={ConstraintName}, tableName={TableName}";

    public override void WriteCanonical(CanonicalWriter writer)
    {
        writer.BeginObject(ChangeName);
        writer.Field("catalogName", CatalogName);
        writer.Field("constraintName", ConstraintName);
        writer.Field("schemaName", SchemaName);
        writer.Field("tableName", TableName);
        writer.Field("uniqueColumns", UniqueColumns);
        writer.EndObject();
    }
}

public sealed record AddCheckConstraintChange : ChangeBase
{
    public string? CatalogName { get; init; }
    public string? SchemaName { get; init; }
    public required string TableName { get; init; }
    public required string ConstraintName { get; init; }
    public required string ConstraintBody { get; init; }
    public bool? Validate { get; init; }
    public bool? Disabled { get; init; }

    public override string ChangeName => "addCheckConstraint";
    public override string Description => $"addCheckConstraint constraintName={ConstraintName}, tableName={TableName}";

    public override void WriteCanonical(CanonicalWriter writer)
    {
        writer.BeginObject(ChangeName);
        writer.Field("catalogName", CatalogName);
        writer.FieldNormalizedSql("constraintBody", ConstraintBody);
        writer.Field("constraintName", ConstraintName);
        writer.Field("disabled", Disabled);
        writer.Field("schemaName", SchemaName);
        writer.Field("tableName", TableName);
        writer.Field("validate", Validate);
        writer.EndObject();
    }
}

public sealed record DropCheckConstraintChange : ChangeBase
{
    public string? CatalogName { get; init; }
    public string? SchemaName { get; init; }
    public required string TableName { get; init; }
    public required string ConstraintName { get; init; }

    public override string ChangeName => "dropCheckConstraint";
    public override string Description => $"dropCheckConstraint constraintName={ConstraintName}, tableName={TableName}";

    public override void WriteCanonical(CanonicalWriter writer)
    {
        writer.BeginObject(ChangeName);
        writer.Field("catalogName", CatalogName);
        writer.Field("constraintName", ConstraintName);
        writer.Field("schemaName", SchemaName);
        writer.Field("tableName", TableName);
        writer.EndObject();
    }
}
