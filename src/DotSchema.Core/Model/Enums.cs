namespace DotSchema.Core.Model;

public enum ObjectQuotingStrategy
{
    Legacy,
    QuoteAllObjects,
    QuoteOnlyReservedWords
}

public enum ExecType
{
    Executed,
    Failed,
    Skipped,
    Reran,
    MarkRan
}

public static class ExecTypeExtensions
{
    public static string ToLiquibaseString(this ExecType execType) => execType switch
    {
        ExecType.Executed => "EXECUTED",
        ExecType.Failed => "FAILED",
        ExecType.Skipped => "SKIPPED",
        ExecType.Reran => "RERAN",
        ExecType.MarkRan => "MARK_RAN",
        _ => "EXECUTED"
    };

    public static ExecType ParseExecType(string? value) => value?.Trim().ToUpperInvariant() switch
    {
        "EXECUTED" => ExecType.Executed,
        "FAILED" => ExecType.Failed,
        "SKIPPED" => ExecType.Skipped,
        "RERAN" => ExecType.Reran,
        "MARK_RAN" or "MARKRAN" => ExecType.MarkRan,
        _ => ExecType.Executed
    };

    public static ObjectQuotingStrategy ParseObjectQuotingStrategy(string? value) =>
        value?.Trim().ToUpperInvariant().Replace("_", "", StringComparison.Ordinal) switch
        {
            "QUOTEALLOBJECTS" => ObjectQuotingStrategy.QuoteAllObjects,
            "QUOTEONLYRESERVEDWORDS" => ObjectQuotingStrategy.QuoteOnlyReservedWords,
            _ => ObjectQuotingStrategy.Legacy
        };
}

public enum OnValidationFail
{
    Halt,
    MarkRan
}

public enum RunOrder
{
    Default,
    First,
    Last
}

public enum ModifySqlMode
{
    Prepend,
    Append,
    Replace,
    RegExpReplace
}
