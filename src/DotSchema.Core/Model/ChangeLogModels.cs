using DotSchema.Core.Changes;
using DotSchema.Core.Preconditions;

namespace DotSchema.Core.Model;

public sealed record PropertyDefinition
{
    public string? Name { get; init; }
    public string? Value { get; init; }
    public string? File { get; init; }
    public string? Dbms { get; init; }
    public string? Context { get; init; }
    public string? Labels { get; init; }
    public bool Global { get; init; } = true;
}

public sealed record IncludeDirective
{
    public required string File { get; init; }
    public bool RelativeToChangelogFile { get; init; }
    public string? Context { get; init; }
    public string? Labels { get; init; }
    public string? Dbms { get; init; }
    public string? LogicalFilePath { get; init; }
    public bool ErrorIfMissing { get; init; } = true;
}

public sealed record IncludeAllDirective
{
    public required string Path { get; init; }
    public bool RelativeToChangelogFile { get; init; }
    public string? Context { get; init; }
    public string? Labels { get; init; }
    public string? Dbms { get; init; }
    public string? ResourceFilter { get; init; }
    public string? ResourceComparator { get; init; }
    public string? EndsWithFilter { get; init; }
    public int? MinDepth { get; init; }
    public int? MaxDepth { get; init; }
    public bool ErrorIfMissingOrEmpty { get; init; } = true;
}

public sealed record RollbackDefinition
{
    public IReadOnlyList<ChangeBase> Changes { get; init; } = [];
    public string? RawSql { get; init; }
    public bool SplitStatements { get; init; } = true;
    public bool StripComments { get; init; } = true;
    public string? EndDelimiter { get; init; }
    public string? ChangeSetId { get; init; }
    public string? ChangeSetAuthor { get; init; }
    public string? ChangeSetPath { get; init; }
    public bool IsExplicitEmpty { get; init; }

    public bool HasCustomRollback =>
        IsExplicitEmpty ||
        !string.IsNullOrWhiteSpace(RawSql) ||
        Changes.Count > 0 ||
        !string.IsNullOrWhiteSpace(ChangeSetId);
}

public sealed record ChangeSet
{
    public required string Id { get; init; }
    public required string Author { get; init; }
    public string FilePath { get; init; } = string.Empty;
    public string? PhysicalFilePath { get; init; }
    public string? LogicalFilePath { get; init; }
    public string? Context { get; init; }
    public string? Labels { get; init; }
    public string? Dbms { get; init; }
    public string? Comment { get; init; }
    public bool RunAlways { get; init; }
    public bool RunOnChange { get; init; }
    public bool FailOnError { get; init; } = true;
    public bool RunInTransaction { get; init; } = true;
    public bool Ignore { get; init; }
    public OnValidationFail OnValidationFail { get; init; } = OnValidationFail.Halt;
    public RunOrder RunOrder { get; init; } = RunOrder.Default;
    public ObjectQuotingStrategy? ObjectQuotingStrategy { get; init; }
    public string? Created { get; init; }
    public string? RunWith { get; init; }
    public IReadOnlyList<string> ValidCheckSums { get; init; } = [];
    public PreconditionSet? Preconditions { get; init; }
    public IReadOnlyList<ChangeBase> Changes { get; init; } = [];
    public IReadOnlyList<RollbackDefinition> Rollbacks { get; init; } = [];
    public IReadOnlyList<ModifySqlRule> ModifySqlRules { get; init; } = [];

#pragma warning disable CS0649 // Reserved internal checksum cache slot for CanonicalChecksumCalculator
    internal string? CachedChecksum;
#pragma warning restore CS0649

    public ChangeSet()
    {
    }

    [System.Diagnostics.CodeAnalysis.SetsRequiredMembers]
    private ChangeSet(ChangeSet original)
    {
        Id = original.Id;
        Author = original.Author;
        FilePath = original.FilePath;
        PhysicalFilePath = original.PhysicalFilePath;
        LogicalFilePath = original.LogicalFilePath;
        Context = original.Context;
        Labels = original.Labels;
        Dbms = original.Dbms;
        Comment = original.Comment;
        RunAlways = original.RunAlways;
        RunOnChange = original.RunOnChange;
        FailOnError = original.FailOnError;
        RunInTransaction = original.RunInTransaction;
        Ignore = original.Ignore;
        OnValidationFail = original.OnValidationFail;
        RunOrder = original.RunOrder;
        ObjectQuotingStrategy = original.ObjectQuotingStrategy;
        Created = original.Created;
        RunWith = original.RunWith;
        ValidCheckSums = original.ValidCheckSums;
        Preconditions = original.Preconditions;
        Changes = original.Changes;
        Rollbacks = original.Rollbacks;
        ModifySqlRules = original.ModifySqlRules;
    }

    public string EffectiveFilePath => string.IsNullOrWhiteSpace(LogicalFilePath) ? FilePath : LogicalFilePath;
    public string Key => $"{EffectiveFilePath}::{Id}::{Author}";
}

public sealed record DatabaseChangeLog
{
    public string FilePath { get; init; } = string.Empty;
    public string? PhysicalFilePath { get; init; }
    public string? LogicalFilePath { get; init; }
    public ObjectQuotingStrategy? ObjectQuotingStrategy { get; init; }
    public string? Context { get; init; }
    public string? Labels { get; init; }
    public IReadOnlyList<PropertyDefinition> Properties { get; init; } = [];
    public PreconditionSet? Preconditions { get; init; }
    public IReadOnlyList<ChangeSet> ChangeSets { get; init; } = [];
    public IReadOnlyList<IncludeDirective> Includes { get; init; } = [];
    public IReadOnlyList<IncludeAllDirective> IncludeAlls { get; init; } = [];
    public IReadOnlyList<ModifySqlRule> ModifySqlRules { get; init; } = [];
}
