using DotSchema.Core.Checksum;

namespace DotSchema.Core.Changes;

public sealed record InsertChange : ChangeBase
{
    public string? CatalogName { get; init; }
    public string? SchemaName { get; init; }
    public required string TableName { get; init; }
    public string? Dbms { get; init; }
    public IReadOnlyList<ColumnConfig> Columns { get; init; } = [];

    public override string ChangeName => "insert";
    public override string Description => $"insert tableName={TableName}";

    public override void WriteCanonical(CanonicalWriter writer)
    {
        writer.BeginObject(ChangeName);
        writer.Field("catalogName", CatalogName);
        writer.Field("columns", Columns, static (w, c) => c.WriteCanonical(w));
        writer.Field("dbms", Dbms);
        writer.Field("schemaName", SchemaName);
        writer.Field("tableName", TableName);
        writer.EndObject();
    }
}

public sealed record UpdateChange : ChangeBase
{
    public string? CatalogName { get; init; }
    public string? SchemaName { get; init; }
    public required string TableName { get; init; }
    public string? Where { get; init; }
    public IReadOnlyList<ColumnConfig> Columns { get; init; } = [];
    public IReadOnlyList<ColumnConfig> WhereParams { get; init; } = [];

    public override string ChangeName => "update";
    public override string Description => $"update tableName={TableName}";

    public override void WriteCanonical(CanonicalWriter writer)
    {
        writer.BeginObject(ChangeName);
        writer.Field("catalogName", CatalogName);
        writer.Field("columns", Columns, static (w, c) => c.WriteCanonical(w));
        writer.Field("schemaName", SchemaName);
        writer.Field("tableName", TableName);
        writer.FieldNormalizedSql("where", Where);
        writer.Field("whereParams", WhereParams, static (w, c) => c.WriteCanonical(w));
        writer.EndObject();
    }
}

public sealed record DeleteChange : ChangeBase
{
    public string? CatalogName { get; init; }
    public string? SchemaName { get; init; }
    public required string TableName { get; init; }
    public string? Where { get; init; }
    public IReadOnlyList<ColumnConfig> WhereParams { get; init; } = [];

    public override string ChangeName => "delete";
    public override string Description => $"delete tableName={TableName}";

    public override void WriteCanonical(CanonicalWriter writer)
    {
        writer.BeginObject(ChangeName);
        writer.Field("catalogName", CatalogName);
        writer.Field("schemaName", SchemaName);
        writer.Field("tableName", TableName);
        writer.FieldNormalizedSql("where", Where);
        writer.Field("whereParams", WhereParams, static (w, c) => c.WriteCanonical(w));
        writer.EndObject();
    }
}

public record LoadDataChange : ChangeBase
{
    public string? CatalogName { get; init; }
    public string? SchemaName { get; init; }
    public required string TableName { get; init; }
    public required string File { get; init; }
    public bool RelativeToChangelogFile { get; init; }
    public string? Encoding { get; init; }
    public string Separator { get; init; } = ",";
    public string QuoteChar { get; init; } = "\"";
    public string? CommentLineStartsWith { get; init; } = "#";
    public bool? UsePreparedStatements { get; init; }
    public IReadOnlyList<LoadDataColumnConfig> Columns { get; init; } = [];

    public override string ChangeName => "loadData";
    public override string Description => $"loadData file={File}, tableName={TableName}";

    public override void WriteCanonical(CanonicalWriter writer)
    {
        writer.BeginObject(ChangeName);
        WriteLoadDataFields(writer);
        writer.EndObject();
    }

    protected void WriteLoadDataFields(CanonicalWriter writer)
    {
        writer.Field("catalogName", CatalogName);
        writer.Field("columns", Columns, static (w, c) => c.WriteCanonical(w));
        writer.Field("commentLineStartsWith", CommentLineStartsWith);
        writer.Field("encoding", Encoding);
        writer.Field("file", File);
        writer.Field("quoteChar", QuoteChar);
        writer.Field("relativeToChangelogFile", RelativeToChangelogFile);
        writer.Field("schemaName", SchemaName);
        writer.Field("separator", Separator);
        writer.Field("tableName", TableName);
        writer.Field("usePreparedStatements", UsePreparedStatements);
    }
}

public sealed record LoadUpdateDataChange : LoadDataChange
{
    public required string PrimaryKey { get; init; }
    public bool OnlyUpdate { get; init; }

    public override string ChangeName => "loadUpdateData";
    public override string Description => $"loadUpdateData file={File}, tableName={TableName}";

    public override void WriteCanonical(CanonicalWriter writer)
    {
        writer.BeginObject(ChangeName);
        WriteLoadDataFields(writer);
        writer.Field("onlyUpdate", OnlyUpdate);
        writer.Field("primaryKey", PrimaryKey);
        writer.EndObject();
    }
}

public sealed record SqlChange : ChangeBase
{
    public required string Sql { get; init; }
    public string? Dbms { get; init; }
    public bool SplitStatements { get; init; } = true;
    public bool StripComments { get; init; }
    public string? EndDelimiter { get; init; }
    public string? Comment { get; init; }

    public override string ChangeName => "sql";
    public override string Description => "sql";

    public override void WriteCanonical(CanonicalWriter writer)
    {
        writer.BeginObject(ChangeName);
        writer.Field("dbms", Dbms);
        writer.Field("endDelimiter", EndDelimiter);
        writer.Field("splitStatements", SplitStatements, defaultValue: true);
        writer.FieldNormalizedSql("sql", Sql);
        writer.Field("stripComments", StripComments, defaultValue: false);
        writer.EndObject();
    }
}

public sealed record SqlFileChange : ChangeBase
{
    public required string Path { get; init; }
    public bool RelativeToChangelogFile { get; init; }
    public string? Encoding { get; init; }
    public string? Dbms { get; init; }
    public bool SplitStatements { get; init; } = true;
    public bool StripComments { get; init; }
    public string? EndDelimiter { get; init; }

    public override string ChangeName => "sqlFile";
    public override string Description => $"sqlFile path={Path}";

    public override void WriteCanonical(CanonicalWriter writer)
    {
        writer.BeginObject(ChangeName);
        writer.Field("dbms", Dbms);
        writer.Field("encoding", Encoding);
        writer.Field("endDelimiter", EndDelimiter);
        writer.Field("path", Path);
        writer.Field("relativeToChangelogFile", RelativeToChangelogFile);
        writer.Field("splitStatements", SplitStatements, defaultValue: true);
        writer.Field("stripComments", StripComments, defaultValue: false);
        writer.EndObject();
    }
}

public sealed record EmptyChange : ChangeBase
{
    public override string ChangeName => "empty";
    public override string Description => "empty";

    public override void WriteCanonical(CanonicalWriter writer)
    {
        writer.BeginObject(ChangeName);
        writer.EndObject();
    }
}

public sealed record StopChange : ChangeBase
{
    public string? Message { get; init; }

    public override string ChangeName => "stop";
    public override string Description => "stop";

    public override void WriteCanonical(CanonicalWriter writer)
    {
        writer.BeginObject(ChangeName);
        writer.Field("message", Message);
        writer.EndObject();
    }
}

public sealed record OutputChange : ChangeBase
{
    public required string Message { get; init; }
    public string? Target { get; init; }

    public override string ChangeName => "output";
    public override string Description => "output";

    public override void WriteCanonical(CanonicalWriter writer)
    {
        writer.BeginObject(ChangeName);
        writer.Field("message", Message);
        writer.Field("target", Target);
        writer.EndObject();
    }
}

public sealed record TagDatabaseChange : ChangeBase
{
    public required string Tag { get; init; }

    public override string ChangeName => "tagDatabase";
    public override string Description => $"tagDatabase tag={Tag}";

    public override void WriteCanonical(CanonicalWriter writer)
    {
        writer.BeginObject(ChangeName);
        writer.Field("tag", Tag);
        writer.EndObject();
    }
}

public sealed record ExecuteCommandChange : ChangeBase
{
    public required string Executable { get; init; }
    public string? Os { get; init; }
    public string? Timeout { get; init; }
    public IReadOnlyList<string> Args { get; init; } = [];

    public override string ChangeName => "executeCommand";
    public override string Description => $"executeCommand executable={Executable}";

    public override void WriteCanonical(CanonicalWriter writer)
    {
        writer.BeginObject(ChangeName);
        writer.Field("args", Args);
        writer.Field("executable", Executable);
        writer.Field("os", Os);
        writer.Field("timeout", Timeout);
        writer.EndObject();
    }
}

public sealed record CustomChange : ChangeBase
{
    public required string ClassName { get; init; }
    public IReadOnlyDictionary<string, string> Params { get; init; } = new Dictionary<string, string>(StringComparer.Ordinal);

    public override string ChangeName => "customChange";
    public override string Description => $"customChange class={ClassName}";

    public override void WriteCanonical(CanonicalWriter writer)
    {
        writer.BeginObject(ChangeName);
        writer.Field("className", ClassName);
        writer.Field("params", Params);
        writer.EndObject();
    }
}

public sealed record AddLookupTableChange : ChangeBase
{
    public string? ExistingTableCatalogName { get; init; }
    public string? ExistingTableSchemaName { get; init; }
    public required string ExistingTableName { get; init; }
    public required string ExistingColumnName { get; init; }
    public string? NewTableCatalogName { get; init; }
    public string? NewTableSchemaName { get; init; }
    public required string NewTableName { get; init; }
    public required string NewColumnName { get; init; }
    public string? NewColumnDataType { get; init; }
    public string? ConstraintName { get; init; }

    public override string ChangeName => "addLookupTable";
    public override string Description => $"addLookupTable existingTableName={ExistingTableName}, newTableName={NewTableName}";

    public override void WriteCanonical(CanonicalWriter writer)
    {
        writer.BeginObject(ChangeName);
        writer.Field("constraintName", ConstraintName);
        writer.Field("existingColumnName", ExistingColumnName);
        writer.Field("existingTableCatalogName", ExistingTableCatalogName);
        writer.Field("existingTableName", ExistingTableName);
        writer.Field("existingTableSchemaName", ExistingTableSchemaName);
        writer.Field("newColumnDataType", NewColumnDataType);
        writer.Field("newColumnName", NewColumnName);
        writer.Field("newTableCatalogName", NewTableCatalogName);
        writer.Field("newTableName", NewTableName);
        writer.Field("newTableSchemaName", NewTableSchemaName);
        writer.EndObject();
    }
}
