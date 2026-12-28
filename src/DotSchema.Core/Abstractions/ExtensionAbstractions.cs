using DotSchema.Core.Sql;

namespace DotSchema.Core.Abstractions;

public interface ICustomChange
{
    string Name { get; }

    IReadOnlyList<SqlStatement> GenerateStatements(
        IReadOnlyDictionary<string, string> parameters,
        IDatabaseDialect dialect,
        SqlGenerationContext context);

    IReadOnlyList<SqlStatement>? GenerateRollbackStatements(
        IReadOnlyDictionary<string, string> parameters,
        IDatabaseDialect dialect,
        SqlGenerationContext context) => null;
}

public sealed record PreconditionCheckResult(bool Passed, string? Message = null);

public interface ICustomPrecondition
{
    string Name { get; }

    Task<PreconditionCheckResult> CheckAsync(
        IReadOnlyDictionary<string, string> parameters,
        IDatabaseConnection connection,
        IDatabaseDialect dialect,
        CancellationToken ct = default);
}

/// <summary>
/// AOT-safe explicit registry for custom changes and custom preconditions (zero reflection).
/// </summary>
public sealed class CustomExtensionRegistry
{
    private readonly Dictionary<string, ICustomChange> _changes = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, ICustomPrecondition> _preconditions = new(StringComparer.OrdinalIgnoreCase);

    public void RegisterChange(string className, ICustomChange change)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(className);
        ArgumentNullException.ThrowIfNull(change);
        _changes[className] = change;
    }

    public void RegisterChange(ICustomChange change)
    {
        ArgumentNullException.ThrowIfNull(change);
        _changes[change.Name] = change;
    }

    public bool TryGetChange(string className, out ICustomChange? change) =>
        _changes.TryGetValue(className, out change);

    public void RegisterPrecondition(string className, ICustomPrecondition precondition)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(className);
        ArgumentNullException.ThrowIfNull(precondition);
        _preconditions[className] = precondition;
    }

    public void RegisterPrecondition(ICustomPrecondition precondition)
    {
        ArgumentNullException.ThrowIfNull(precondition);
        _preconditions[precondition.Name] = precondition;
    }

    public bool TryGetPrecondition(string className, out ICustomPrecondition? precondition) =>
        _preconditions.TryGetValue(className, out precondition);
}
