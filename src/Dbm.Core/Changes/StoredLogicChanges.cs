using Dbm.Core.Checksum;

namespace Dbm.Core.Changes;

public sealed record CreateProcedureChange : ChangeBase
{
    public string? CatalogName { get; init; }
    public string? SchemaName { get; init; }
    public string? ProcedureName { get; init; }
    public string? ProcedureText { get; init; }
    public string? Path { get; init; }
    public bool? RelativeToChangelogFile { get; init; }
    public string? Encoding { get; init; }
    public string? Dbms { get; init; }
    public string? Comments { get; init; }
    public bool? ReplaceIfExists { get; init; }

    public override string ChangeName => "createProcedure";
    public override string Description => ProcedureName is not null
        ? $"createProcedure procedureName={ProcedureName}"
        : "createProcedure";

    public override void WriteCanonical(CanonicalWriter writer)
    {
        writer.BeginObject(ChangeName);
        writer.Field("catalogName", CatalogName);
        writer.Field("comments", Comments);
        writer.Field("dbms", Dbms);
        writer.Field("encoding", Encoding);
        writer.Field("path", Path);
        writer.Field("procedureName", ProcedureName);
        writer.FieldNormalizedSql("procedureText", ProcedureText);
        writer.Field("relativeToChangelogFile", RelativeToChangelogFile);
        writer.Field("replaceIfExists", ReplaceIfExists);
        writer.Field("schemaName", SchemaName);
        writer.EndObject();
    }

    internal void WriteCanonicalV9Object(CanonicalWriter writer)
    {
        writer.BeginObject(ChangeName);
        writer.Field("catalogName", CatalogName);
        writer.Field("comments", Comments);
        writer.Field("procedureName", ProcedureName);
        writer.Field("replaceIfExists", ReplaceIfExists);
        writer.Field("schemaName", SchemaName);
        writer.EndObject();
    }
}

public sealed record DropProcedureChange : ChangeBase
{
    public string? CatalogName { get; init; }
    public string? SchemaName { get; init; }
    public required string ProcedureName { get; init; }

    public override string ChangeName => "dropProcedure";
    public override string Description => $"dropProcedure procedureName={ProcedureName}";

    public override void WriteCanonical(CanonicalWriter writer)
    {
        writer.BeginObject(ChangeName);
        writer.Field("catalogName", CatalogName);
        writer.Field("procedureName", ProcedureName);
        writer.Field("schemaName", SchemaName);
        writer.EndObject();
    }
}

public sealed record CreateTriggerChange : ChangeBase
{
    public string? CatalogName { get; init; }
    public string? SchemaName { get; init; }
    public required string TriggerName { get; init; }
    public string? TableName { get; init; }
    public string? TriggerBody { get; init; }
    public string? Path { get; init; }
    public bool? RelativeToChangelogFile { get; init; }
    public string? Encoding { get; init; }
    public string? Dbms { get; init; }
    public bool? ReplaceIfExists { get; init; }
    public bool? Disabled { get; init; }

    public override string ChangeName => "createTrigger";
    public override string Description => $"createTrigger triggerName={TriggerName}";

    public override void WriteCanonical(CanonicalWriter writer)
    {
        writer.BeginObject(ChangeName);
        writer.Field("catalogName", CatalogName);
        writer.Field("dbms", Dbms);
        writer.Field("disabled", Disabled);
        writer.Field("encoding", Encoding);
        writer.Field("path", Path);
        writer.Field("relativeToChangelogFile", RelativeToChangelogFile);
        writer.Field("replaceIfExists", ReplaceIfExists);
        writer.Field("schemaName", SchemaName);
        writer.Field("tableName", TableName);
        writer.FieldNormalizedSql("triggerBody", TriggerBody);
        writer.Field("triggerName", TriggerName);
        writer.EndObject();
    }
}

public sealed record DropTriggerChange : ChangeBase
{
    public string? CatalogName { get; init; }
    public string? SchemaName { get; init; }
    public required string TriggerName { get; init; }
    public string? TableName { get; init; }

    public override string ChangeName => "dropTrigger";
    public override string Description => $"dropTrigger triggerName={TriggerName}";

    public override void WriteCanonical(CanonicalWriter writer)
    {
        writer.BeginObject(ChangeName);
        writer.Field("catalogName", CatalogName);
        writer.Field("schemaName", SchemaName);
        writer.Field("tableName", TableName);
        writer.Field("triggerName", TriggerName);
        writer.EndObject();
    }
}

public sealed record CreateFunctionChange : ChangeBase
{
    public string? CatalogName { get; init; }
    public string? SchemaName { get; init; }
    public required string FunctionName { get; init; }
    public string? FunctionBody { get; init; }
    public string? Path { get; init; }
    public bool? RelativeToChangelogFile { get; init; }
    public string? Encoding { get; init; }
    public string? Dbms { get; init; }
    public bool? ReplaceIfExists { get; init; }

    public override string ChangeName => "createFunction";
    public override string Description => $"createFunction functionName={FunctionName}";

    public override void WriteCanonical(CanonicalWriter writer)
    {
        writer.BeginObject(ChangeName);
        writer.Field("catalogName", CatalogName);
        writer.Field("dbms", Dbms);
        writer.Field("encoding", Encoding);
        writer.FieldNormalizedSql("functionBody", FunctionBody);
        writer.Field("functionName", FunctionName);
        writer.Field("path", Path);
        writer.Field("relativeToChangelogFile", RelativeToChangelogFile);
        writer.Field("replaceIfExists", ReplaceIfExists);
        writer.Field("schemaName", SchemaName);
        writer.EndObject();
    }
}

public sealed record DropFunctionChange : ChangeBase
{
    public string? CatalogName { get; init; }
    public string? SchemaName { get; init; }
    public required string FunctionName { get; init; }

    public override string ChangeName => "dropFunction";
    public override string Description => $"dropFunction functionName={FunctionName}";

    public override void WriteCanonical(CanonicalWriter writer)
    {
        writer.BeginObject(ChangeName);
        writer.Field("catalogName", CatalogName);
        writer.Field("functionName", FunctionName);
        writer.Field("schemaName", SchemaName);
        writer.EndObject();
    }
}

public sealed record CreatePackageChange : ChangeBase
{
    public string? CatalogName { get; init; }
    public string? SchemaName { get; init; }
    public required string PackageName { get; init; }
    public string? PackageText { get; init; }
    public string? Path { get; init; }
    public bool? RelativeToChangelogFile { get; init; }
    public string? Encoding { get; init; }
    public string? Dbms { get; init; }
    public bool? ReplaceIfExists { get; init; }

    public override string ChangeName => "createPackage";
    public override string Description => $"createPackage packageName={PackageName}";

    public override void WriteCanonical(CanonicalWriter writer)
    {
        writer.BeginObject(ChangeName);
        writer.Field("catalogName", CatalogName);
        writer.Field("dbms", Dbms);
        writer.Field("encoding", Encoding);
        writer.Field("packageName", PackageName);
        writer.FieldNormalizedSql("packageText", PackageText);
        writer.Field("path", Path);
        writer.Field("relativeToChangelogFile", RelativeToChangelogFile);
        writer.Field("replaceIfExists", ReplaceIfExists);
        writer.Field("schemaName", SchemaName);
        writer.EndObject();
    }
}

public sealed record CreatePackageBodyChange : ChangeBase
{
    public string? CatalogName { get; init; }
    public string? SchemaName { get; init; }
    public required string PackageName { get; init; }
    public string? PackageBodyText { get; init; }
    public string? Path { get; init; }
    public bool? RelativeToChangelogFile { get; init; }
    public string? Encoding { get; init; }
    public string? Dbms { get; init; }
    public bool? ReplaceIfExists { get; init; }

    public override string ChangeName => "createPackageBody";
    public override string Description => $"createPackageBody packageName={PackageName}";

    public override void WriteCanonical(CanonicalWriter writer)
    {
        writer.BeginObject(ChangeName);
        writer.Field("catalogName", CatalogName);
        writer.Field("dbms", Dbms);
        writer.Field("encoding", Encoding);
        writer.FieldNormalizedSql("packageBodyText", PackageBodyText);
        writer.Field("packageName", PackageName);
        writer.Field("path", Path);
        writer.Field("relativeToChangelogFile", RelativeToChangelogFile);
        writer.Field("replaceIfExists", ReplaceIfExists);
        writer.Field("schemaName", SchemaName);
        writer.EndObject();
    }
}

public sealed record DropPackageChange : ChangeBase
{
    public string? CatalogName { get; init; }
    public string? SchemaName { get; init; }
    public required string PackageName { get; init; }

    public override string ChangeName => "dropPackage";
    public override string Description => $"dropPackage packageName={PackageName}";

    public override void WriteCanonical(CanonicalWriter writer)
    {
        writer.BeginObject(ChangeName);
        writer.Field("catalogName", CatalogName);
        writer.Field("packageName", PackageName);
        writer.Field("schemaName", SchemaName);
        writer.EndObject();
    }
}

public sealed record DropPackageBodyChange : ChangeBase
{
    public string? CatalogName { get; init; }
    public string? SchemaName { get; init; }
    public required string PackageName { get; init; }

    public override string ChangeName => "dropPackageBody";
    public override string Description => $"dropPackageBody packageName={PackageName}";

    public override void WriteCanonical(CanonicalWriter writer)
    {
        writer.BeginObject(ChangeName);
        writer.Field("catalogName", CatalogName);
        writer.Field("packageName", PackageName);
        writer.Field("schemaName", SchemaName);
        writer.EndObject();
    }
}
