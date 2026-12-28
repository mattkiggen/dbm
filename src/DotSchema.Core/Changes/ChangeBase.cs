using DotSchema.Core.Checksum;

namespace DotSchema.Core.Changes;

public abstract record ChangeBase
{
    public abstract string ChangeName { get; }

    public virtual string Description => ChangeName;

    public abstract void WriteCanonical(CanonicalWriter writer);

    public string CanonicalSerialize()
    {
        var writer = new CanonicalWriter();
        WriteCanonical(writer);
        return writer.ToString();
    }
}

public sealed record ConstraintsConfig
{
    public bool? Nullable { get; init; }
    public string? NotNullConstraintName { get; init; }
    public bool? PrimaryKey { get; init; }
    public string? PrimaryKeyName { get; init; }
    public string? PrimaryKeyTablespace { get; init; }
    public bool? Unique { get; init; }
    public string? UniqueConstraintName { get; init; }
    public string? References { get; init; }
    public string? ReferencedTableCatalogName { get; init; }
    public string? ReferencedTableSchemaName { get; init; }
    public string? ReferencedTableName { get; init; }
    public string? ReferencedColumnNames { get; init; }
    public string? ForeignKeyName { get; init; }
    public bool? DeleteCascade { get; init; }
    public bool? Deferrable { get; init; }
    public bool? InitiallyDeferred { get; init; }
    public string? CheckConstraint { get; init; }
    public bool? ValidateNullable { get; init; }
    public bool? ValidateUnique { get; init; }
    public bool? ValidatePrimaryKey { get; init; }
    public bool? ValidateForeignKey { get; init; }

    public void WriteCanonical(CanonicalWriter writer)
    {
        writer.BeginObject("constraints");
        writer.Field("checkConstraint", CheckConstraint);
        writer.Field("deferrable", Deferrable);
        writer.Field("deleteCascade", DeleteCascade);
        writer.Field("foreignKeyName", ForeignKeyName);
        writer.Field("initiallyDeferred", InitiallyDeferred);
        writer.Field("notNullConstraintName", NotNullConstraintName);
        writer.Field("nullable", Nullable);
        writer.Field("primaryKey", PrimaryKey);
        writer.Field("primaryKeyName", PrimaryKeyName);
        writer.Field("primaryKeyTablespace", PrimaryKeyTablespace);
        writer.Field("referencedColumnNames", ReferencedColumnNames);
        writer.Field("referencedTableCatalogName", ReferencedTableCatalogName);
        writer.Field("referencedTableName", ReferencedTableName);
        writer.Field("referencedTableSchemaName", ReferencedTableSchemaName);
        writer.Field("references", References);
        writer.Field("unique", Unique);
        writer.Field("uniqueConstraintName", UniqueConstraintName);
        writer.Field("validateForeignKey", ValidateForeignKey);
        writer.Field("validateNullable", ValidateNullable);
        writer.Field("validatePrimaryKey", ValidatePrimaryKey);
        writer.Field("validateUnique", ValidateUnique);
        writer.EndObject();
    }
}

public sealed record ColumnConfig
{
    public required string Name { get; init; }
    public string? Type { get; init; }
    public string? Value { get; init; }
    public string? ValueNumeric { get; init; }
    public bool? ValueBoolean { get; init; }
    public string? ValueDate { get; init; }
    public string? ValueComputed { get; init; }
    public string? ValueSequenceNext { get; init; }
    public string? ValueSequenceCurrent { get; init; }
    public string? ValueBlobFile { get; init; }
    public string? ValueClobFile { get; init; }
    public string? DefaultValue { get; init; }
    public string? DefaultValueNumeric { get; init; }
    public bool? DefaultValueBoolean { get; init; }
    public string? DefaultValueDate { get; init; }
    public string? DefaultValueComputed { get; init; }
    public string? DefaultValueSequenceNext { get; init; }
    public string? DefaultValueConstraintName { get; init; }
    public bool? AutoIncrement { get; init; }
    public long? StartWith { get; init; }
    public long? IncrementBy { get; init; }
    public string? GenerationType { get; init; }
    public bool? DefaultOnNull { get; init; }
    public string? Remarks { get; init; }
    public string? Encoding { get; init; }
    public bool? Computed { get; init; }
    public bool? Descending { get; init; }
    public ConstraintsConfig? Constraints { get; init; }
    public string? BeforeColumn { get; init; }
    public string? AfterColumn { get; init; }
    public int? Position { get; init; }

    public void WriteCanonical(CanonicalWriter writer)
    {
        writer.BeginObject("column");
        writer.Field("afterColumn", AfterColumn);
        writer.Field("autoIncrement", AutoIncrement);
        writer.Field("beforeColumn", BeforeColumn);
        writer.Field("computed", Computed);
        if (Constraints is not null)
        {
            writer.WriteRaw("constraints=");
            Constraints.WriteCanonical(writer);
            writer.WriteRaw(";");
        }

        writer.Field("defaultOnNull", DefaultOnNull);
        writer.Field("defaultValue", DefaultValue);
        writer.Field("defaultValueBoolean", DefaultValueBoolean);
        writer.Field("defaultValueComputed", DefaultValueComputed);
        writer.Field("defaultValueConstraintName", DefaultValueConstraintName);
        writer.Field("defaultValueDate", DefaultValueDate);
        writer.Field("defaultValueNumeric", DefaultValueNumeric);
        writer.Field("defaultValueSequenceNext", DefaultValueSequenceNext);
        writer.Field("descending", Descending);
        writer.Field("encoding", Encoding);
        writer.Field("generationType", GenerationType);
        writer.Field("incrementBy", IncrementBy);
        writer.Field("name", Name);
        writer.Field("position", Position);
        writer.Field("remarks", Remarks);
        writer.Field("startWith", StartWith);
        writer.Field("type", Type);
        writer.Field("value", Value);
        writer.Field("valueBlobFile", ValueBlobFile);
        writer.Field("valueBoolean", ValueBoolean);
        writer.Field("valueClobFile", ValueClobFile);
        writer.Field("valueComputed", ValueComputed);
        writer.Field("valueDate", ValueDate);
        writer.Field("valueNumeric", ValueNumeric);
        writer.Field("valueSequenceCurrent", ValueSequenceCurrent);
        writer.Field("valueSequenceNext", ValueSequenceNext);
        writer.EndObject();
    }
}

public enum LoadDataColumnType
{
    String,
    Numeric,
    Date,
    Boolean,
    Computed,
    Sequence,
    Blob,
    Clob,
    Uuid,
    Skip,
    Unknown
}

public sealed record LoadDataColumnConfig
{
    public string? Name { get; init; }
    public string? Header { get; init; }
    public int? Index { get; init; }
    public LoadDataColumnType? Type { get; init; }
    public string? DefaultValue { get; init; }
    public string? DefaultValueNumeric { get; init; }
    public bool? DefaultValueBoolean { get; init; }
    public string? DefaultValueDate { get; init; }
    public string? DefaultValueComputed { get; init; }
    public bool? AllowUpdate { get; init; }
    public string? NullPlaceholder { get; init; }

    public void WriteCanonical(CanonicalWriter writer)
    {
        writer.BeginObject("loadDataColumn");
        writer.Field("allowUpdate", AllowUpdate);
        writer.Field("defaultValue", DefaultValue);
        writer.Field("defaultValueBoolean", DefaultValueBoolean);
        writer.Field("defaultValueComputed", DefaultValueComputed);
        writer.Field("defaultValueDate", DefaultValueDate);
        writer.Field("defaultValueNumeric", DefaultValueNumeric);
        writer.Field("header", Header);
        writer.Field("index", Index);
        writer.Field("name", Name);
        writer.Field("nullPlaceholder", NullPlaceholder);
        writer.Field("type", Type?.ToString());
        writer.EndObject();
    }
}
