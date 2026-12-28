using DotSchema.Core.Model;

namespace DotSchema.Core.Preconditions;

public enum PreconditionOnFail
{
    Halt,
    Continue,
    MarkRan,
    Warn
}

public enum PreconditionOnError
{
    Halt,
    Continue,
    MarkRan,
    Warn
}

public enum PreconditionOnSqlOutput
{
    Ignore,
    Test,
    Fail
}

public static class PreconditionActionParser
{
    public static PreconditionOnFail ParseOnFail(string? value) => value?.Trim().ToUpperInvariant() switch
    {
        "CONTINUE" => PreconditionOnFail.Continue,
        "MARK_RAN" or "MARKRAN" => PreconditionOnFail.MarkRan,
        "WARN" => PreconditionOnFail.Warn,
        _ => PreconditionOnFail.Halt
    };

    public static PreconditionOnError ParseOnError(string? value) => value?.Trim().ToUpperInvariant() switch
    {
        "CONTINUE" => PreconditionOnError.Continue,
        "MARK_RAN" or "MARKRAN" => PreconditionOnError.MarkRan,
        "WARN" => PreconditionOnError.Warn,
        _ => PreconditionOnError.Halt
    };

    public static PreconditionOnSqlOutput ParseOnSqlOutput(string? value) => value?.Trim().ToUpperInvariant() switch
    {
        "TEST" => PreconditionOnSqlOutput.Test,
        "FAIL" => PreconditionOnSqlOutput.Fail,
        _ => PreconditionOnSqlOutput.Ignore
    };
}

public abstract record PreconditionBase
{
    public abstract string Name { get; }
}

public sealed record PreconditionSet
{
    public PreconditionOnFail OnFail { get; init; } = PreconditionOnFail.Halt;
    public PreconditionOnError OnError { get; init; } = PreconditionOnError.Halt;
    public PreconditionOnSqlOutput OnSqlOutput { get; init; } = PreconditionOnSqlOutput.Ignore;
    public string? OnFailMessage { get; init; }
    public string? OnErrorMessage { get; init; }
    public IReadOnlyList<PreconditionBase> Preconditions { get; init; } = [];
}

public sealed record AndPrecondition : PreconditionBase
{
    public IReadOnlyList<PreconditionBase> Preconditions { get; init; } = [];
    public override string Name => "and";
}

public sealed record OrPrecondition : PreconditionBase
{
    public IReadOnlyList<PreconditionBase> Preconditions { get; init; } = [];
    public override string Name => "or";
}

public sealed record NotPrecondition : PreconditionBase
{
    public IReadOnlyList<PreconditionBase> Preconditions { get; init; } = [];
    public override string Name => "not";
}

public sealed record DbmsPrecondition : PreconditionBase
{
    public required string Type { get; init; }
    public override string Name => "dbms";
}

public sealed record RunningAsPrecondition : PreconditionBase
{
    public required string Username { get; init; }
    public override string Name => "runningAs";
}

public sealed record ChangeSetExecutedPrecondition : PreconditionBase
{
    public required string Id { get; init; }
    public required string Author { get; init; }
    public required string ChangeLogFile { get; init; }
    public override string Name => "changeSetExecuted";
}

public sealed record ChangeLogPropertyDefinedPrecondition : PreconditionBase
{
    public required string Property { get; init; }
    public string? Value { get; init; }
    public override string Name => "changeLogPropertyDefined";
}

public sealed record TableExistsPrecondition : PreconditionBase
{
    public string? CatalogName { get; init; }
    public string? SchemaName { get; init; }
    public required string TableName { get; init; }
    public override string Name => "tableExists";
}

public sealed record ColumnExistsPrecondition : PreconditionBase
{
    public string? CatalogName { get; init; }
    public string? SchemaName { get; init; }
    public required string TableName { get; init; }
    public required string ColumnName { get; init; }
    public override string Name => "columnExists";
}

public sealed record IndexExistsPrecondition : PreconditionBase
{
    public string? CatalogName { get; init; }
    public string? SchemaName { get; init; }
    public string? TableName { get; init; }
    public string? IndexName { get; init; }
    public string? ColumnNames { get; init; }
    public override string Name => "indexExists";
}

public sealed record ViewExistsPrecondition : PreconditionBase
{
    public string? CatalogName { get; init; }
    public string? SchemaName { get; init; }
    public required string ViewName { get; init; }
    public override string Name => "viewExists";
}

public sealed record ForeignKeyConstraintExistsPrecondition : PreconditionBase
{
    public string? CatalogName { get; init; }
    public string? SchemaName { get; init; }
    public string? ForeignKeyTableName { get; init; }
    public required string ForeignKeyName { get; init; }
    public override string Name => "foreignKeyConstraintExists";
}

public sealed record PrimaryKeyExistsPrecondition : PreconditionBase
{
    public string? CatalogName { get; init; }
    public string? SchemaName { get; init; }
    public string? TableName { get; init; }
    public string? PrimaryKeyName { get; init; }
    public override string Name => "primaryKeyExists";
}

public sealed record UniqueConstraintExistsPrecondition : PreconditionBase
{
    public string? CatalogName { get; init; }
    public string? SchemaName { get; init; }
    public string? TableName { get; init; }
    public string? ConstraintName { get; init; }
    public string? ColumnNames { get; init; }
    public override string Name => "uniqueConstraintExists";
}

public sealed record SequenceExistsPrecondition : PreconditionBase
{
    public string? CatalogName { get; init; }
    public string? SchemaName { get; init; }
    public required string SequenceName { get; init; }
    public override string Name => "sequenceExists";
}

public sealed record RowCountPrecondition : PreconditionBase
{
    public string? CatalogName { get; init; }
    public string? SchemaName { get; init; }
    public required string TableName { get; init; }
    public long ExpectedRows { get; init; }
    public override string Name => "rowCount";
}

public sealed record TableIsEmptyPrecondition : PreconditionBase
{
    public string? CatalogName { get; init; }
    public string? SchemaName { get; init; }
    public required string TableName { get; init; }
    public override string Name => "tableIsEmpty";
}

public sealed record SqlCheckPrecondition : PreconditionBase
{
    public required string ExpectedResult { get; init; }
    public required string Sql { get; init; }
    public override string Name => "sqlCheck";
}

public sealed record ExpectedQuotingStrategyPrecondition : PreconditionBase
{
    public required ObjectQuotingStrategy Strategy { get; init; }
    public override string Name => "expectedQuotingStrategy";
}

public sealed record CustomPrecondition : PreconditionBase
{
    public required string ClassName { get; init; }
    public IReadOnlyDictionary<string, string> Params { get; init; } = new Dictionary<string, string>(StringComparer.Ordinal);
    public override string Name => "customPrecondition";
}
