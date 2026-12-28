using DotSchema.Core.Checksum;

namespace DotSchema.Core.Changes;

public sealed record AddColumnChange : ChangeBase
{
    public string? CatalogName { get; init; }
    public string? SchemaName { get; init; }
    public required string TableName { get; init; }
    public IReadOnlyList<ColumnConfig> Columns { get; init; } = [];

    public override string ChangeName => "addColumn";
    public override string Description => $"addColumn tableName={TableName}";

    public override void WriteCanonical(CanonicalWriter writer)
    {
        writer.BeginObject(ChangeName);
        writer.Field("catalogName", CatalogName);
        writer.Field("columns", Columns, static (w, c) => c.WriteCanonical(w));
        writer.Field("schemaName", SchemaName);
        writer.Field("tableName", TableName);
        writer.EndObject();
    }
}

public sealed record DropColumnChange : ChangeBase
{
    public string? CatalogName { get; init; }
    public string? SchemaName { get; init; }
    public required string TableName { get; init; }
    public string? ColumnName { get; init; }
    public IReadOnlyList<ColumnConfig> Columns { get; init; } = [];

    public override string ChangeName => "dropColumn";
    public override string Description => ColumnName is not null
        ? $"dropColumn columnName={ColumnName}, tableName={TableName}"
        : $"dropColumn tableName={TableName}";

    public override void WriteCanonical(CanonicalWriter writer)
    {
        writer.BeginObject(ChangeName);
        writer.Field("catalogName", CatalogName);
        writer.Field("columnName", ColumnName);
        writer.Field("columns", Columns, static (w, c) => c.WriteCanonical(w));
        writer.Field("schemaName", SchemaName);
        writer.Field("tableName", TableName);
        writer.EndObject();
    }
}

public sealed record RenameColumnChange : ChangeBase
{
    public string? CatalogName { get; init; }
    public string? SchemaName { get; init; }
    public required string TableName { get; init; }
    public required string OldColumnName { get; init; }
    public required string NewColumnName { get; init; }
    public string? ColumnDataType { get; init; }
    public string? Remarks { get; init; }

    public override string ChangeName => "renameColumn";
    public override string Description => $"renameColumn newColumnName={NewColumnName}, oldColumnName={OldColumnName}, tableName={TableName}";

    public override void WriteCanonical(CanonicalWriter writer)
    {
        writer.BeginObject(ChangeName);
        writer.Field("catalogName", CatalogName);
        writer.Field("columnDataType", ColumnDataType);
        writer.Field("newColumnName", NewColumnName);
        writer.Field("oldColumnName", OldColumnName);
        writer.Field("remarks", Remarks);
        writer.Field("schemaName", SchemaName);
        writer.Field("tableName", TableName);
        writer.EndObject();
    }
}

public sealed record ModifyDataTypeChange : ChangeBase
{
    public string? CatalogName { get; init; }
    public string? SchemaName { get; init; }
    public required string TableName { get; init; }
    public required string ColumnName { get; init; }
    public required string NewDataType { get; init; }

    public override string ChangeName => "modifyDataType";
    public override string Description => $"modifyDataType columnName={ColumnName}, newDataType={NewDataType}, tableName={TableName}";

    public override void WriteCanonical(CanonicalWriter writer)
    {
        writer.BeginObject(ChangeName);
        writer.Field("catalogName", CatalogName);
        writer.Field("columnName", ColumnName);
        writer.Field("newDataType", NewDataType);
        writer.Field("schemaName", SchemaName);
        writer.Field("tableName", TableName);
        writer.EndObject();
    }
}

public sealed record AddAutoIncrementChange : ChangeBase
{
    public string? CatalogName { get; init; }
    public string? SchemaName { get; init; }
    public required string TableName { get; init; }
    public required string ColumnName { get; init; }
    public string? ColumnDataType { get; init; }
    public long? StartWith { get; init; }
    public long? IncrementBy { get; init; }
    public string? GenerationType { get; init; }
    public bool? DefaultOnNull { get; init; }

    public override string ChangeName => "addAutoIncrement";
    public override string Description => $"addAutoIncrement columnName={ColumnName}, tableName={TableName}";

    public override void WriteCanonical(CanonicalWriter writer)
    {
        writer.BeginObject(ChangeName);
        writer.Field("catalogName", CatalogName);
        writer.Field("columnDataType", ColumnDataType);
        writer.Field("columnName", ColumnName);
        writer.Field("defaultOnNull", DefaultOnNull);
        writer.Field("generationType", GenerationType);
        writer.Field("incrementBy", IncrementBy);
        writer.Field("schemaName", SchemaName);
        writer.Field("startWith", StartWith);
        writer.Field("tableName", TableName);
        writer.EndObject();
    }
}

public sealed record AddDefaultValueChange : ChangeBase
{
    public string? CatalogName { get; init; }
    public string? SchemaName { get; init; }
    public required string TableName { get; init; }
    public required string ColumnName { get; init; }
    public string? ColumnDataType { get; init; }
    public string? DefaultValue { get; init; }
    public string? DefaultValueNumeric { get; init; }
    public bool? DefaultValueBoolean { get; init; }
    public string? DefaultValueDate { get; init; }
    public string? DefaultValueComputed { get; init; }
    public string? DefaultValueSequenceNext { get; init; }
    public string? DefaultValueConstraintName { get; init; }

    public override string ChangeName => "addDefaultValue";
    public override string Description => $"addDefaultValue columnName={ColumnName}, tableName={TableName}";

    public override void WriteCanonical(CanonicalWriter writer)
    {
        writer.BeginObject(ChangeName);
        writer.Field("catalogName", CatalogName);
        writer.Field("columnDataType", ColumnDataType);
        writer.Field("columnName", ColumnName);
        writer.Field("defaultValue", DefaultValue);
        writer.Field("defaultValueBoolean", DefaultValueBoolean);
        writer.Field("defaultValueComputed", DefaultValueComputed);
        writer.Field("defaultValueConstraintName", DefaultValueConstraintName);
        writer.Field("defaultValueDate", DefaultValueDate);
        writer.Field("defaultValueNumeric", DefaultValueNumeric);
        writer.Field("defaultValueSequenceNext", DefaultValueSequenceNext);
        writer.Field("schemaName", SchemaName);
        writer.Field("tableName", TableName);
        writer.EndObject();
    }
}

public sealed record DropDefaultValueChange : ChangeBase
{
    public string? CatalogName { get; init; }
    public string? SchemaName { get; init; }
    public required string TableName { get; init; }
    public required string ColumnName { get; init; }
    public string? ColumnDataType { get; init; }

    public override string ChangeName => "dropDefaultValue";
    public override string Description => $"dropDefaultValue columnName={ColumnName}, tableName={TableName}";

    public override void WriteCanonical(CanonicalWriter writer)
    {
        writer.BeginObject(ChangeName);
        writer.Field("catalogName", CatalogName);
        writer.Field("columnDataType", ColumnDataType);
        writer.Field("columnName", ColumnName);
        writer.Field("schemaName", SchemaName);
        writer.Field("tableName", TableName);
        writer.EndObject();
    }
}

public sealed record AddNotNullConstraintChange : ChangeBase
{
    public string? CatalogName { get; init; }
    public string? SchemaName { get; init; }
    public required string TableName { get; init; }
    public required string ColumnName { get; init; }
    public string? ColumnDataType { get; init; }
    public string? DefaultNullValue { get; init; }
    public string? ConstraintName { get; init; }
    public bool? Validate { get; init; }

    public override string ChangeName => "addNotNullConstraint";
    public override string Description => $"addNotNullConstraint columnName={ColumnName}, tableName={TableName}";

    public override void WriteCanonical(CanonicalWriter writer)
    {
        writer.BeginObject(ChangeName);
        writer.Field("catalogName", CatalogName);
        writer.Field("columnDataType", ColumnDataType);
        writer.Field("columnName", ColumnName);
        writer.Field("constraintName", ConstraintName);
        writer.Field("defaultNullValue", DefaultNullValue);
        writer.Field("schemaName", SchemaName);
        writer.Field("tableName", TableName);
        writer.Field("validate", Validate);
        writer.EndObject();
    }
}

public sealed record DropNotNullConstraintChange : ChangeBase
{
    public string? CatalogName { get; init; }
    public string? SchemaName { get; init; }
    public required string TableName { get; init; }
    public required string ColumnName { get; init; }
    public string? ColumnDataType { get; init; }
    public string? ConstraintName { get; init; }

    public override string ChangeName => "dropNotNullConstraint";
    public override string Description => $"dropNotNullConstraint columnName={ColumnName}, tableName={TableName}";

    public override void WriteCanonical(CanonicalWriter writer)
    {
        writer.BeginObject(ChangeName);
        writer.Field("catalogName", CatalogName);
        writer.Field("columnDataType", ColumnDataType);
        writer.Field("columnName", ColumnName);
        writer.Field("constraintName", ConstraintName);
        writer.Field("schemaName", SchemaName);
        writer.Field("tableName", TableName);
        writer.EndObject();
    }
}

public sealed record SetColumnRemarksChange : ChangeBase
{
    public string? CatalogName { get; init; }
    public string? SchemaName { get; init; }
    public required string TableName { get; init; }
    public required string ColumnName { get; init; }
    public string? ColumnDataType { get; init; }
    public string? Remarks { get; init; }

    public override string ChangeName => "setColumnRemarks";
    public override string Description => $"setColumnRemarks columnName={ColumnName}, tableName={TableName}";

    public override void WriteCanonical(CanonicalWriter writer)
    {
        writer.BeginObject(ChangeName);
        writer.Field("catalogName", CatalogName);
        writer.Field("columnDataType", ColumnDataType);
        writer.Field("columnName", ColumnName);
        writer.Field("remarks", Remarks);
        writer.Field("schemaName", SchemaName);
        writer.Field("tableName", TableName);
        writer.EndObject();
    }
}

public sealed record MergeColumnsChange : ChangeBase
{
    public string? CatalogName { get; init; }
    public string? SchemaName { get; init; }
    public required string TableName { get; init; }
    public required string Column1Name { get; init; }
    public string? JoinString { get; init; }
    public required string Column2Name { get; init; }
    public required string FinalColumnName { get; init; }
    public required string FinalColumnType { get; init; }

    public override string ChangeName => "mergeColumns";
    public override string Description => $"mergeColumns finalColumnName={FinalColumnName}, tableName={TableName}";

    public override void WriteCanonical(CanonicalWriter writer)
    {
        writer.BeginObject(ChangeName);
        writer.Field("catalogName", CatalogName);
        writer.Field("column1Name", Column1Name);
        writer.Field("column2Name", Column2Name);
        writer.Field("finalColumnName", FinalColumnName);
        writer.Field("finalColumnType", FinalColumnType);
        writer.Field("joinString", JoinString);
        writer.Field("schemaName", SchemaName);
        writer.Field("tableName", TableName);
        writer.EndObject();
    }
}
