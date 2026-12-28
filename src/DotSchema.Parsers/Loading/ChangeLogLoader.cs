using DotSchema.Core.Abstractions;
using DotSchema.Core.Exceptions;
using DotSchema.Core.Expressions;
using DotSchema.Core.Model;

namespace DotSchema.Parsers.Loading;

public sealed class ChangeLogLoader : IChangeLogLoader
{
    private readonly IReadOnlyList<IChangeLogParser> _parsers;
    private readonly IPropertiesFileParser _propertiesParser;

    public ChangeLogLoader(
        IReadOnlyList<IChangeLogParser> parsers,
        IPropertiesFileParser propertiesParser)
    {
        _parsers = parsers ?? throw new ArgumentNullException(nameof(parsers));
        _propertiesParser = propertiesParser ?? throw new ArgumentNullException(nameof(propertiesParser));
    }

    public DatabaseChangeLog Load(
        string rootChangeLogPath,
        IResourceAccessor resourceAccessor,
        PropertySubstitutor? properties = null,
        string? targetDbms = null,
        IEnumerable<string>? runtimeContexts = null,
        string? runtimeLabelFilter = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(rootChangeLogPath);
        ArgumentNullException.ThrowIfNull(resourceAccessor);

        var effectiveProps = properties ?? new PropertySubstitutor();
        var activeStack = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var contextList = runtimeContexts?.ToList();

        return LoadRecursive(
            rootChangeLogPath,
            resourceAccessor,
            effectiveProps,
            targetDbms,
            contextList,
            runtimeLabelFilter,
            inheritedContext: null,
            inheritedLabels: null,
            inheritedDbms: null,
            inheritedLogicalFilePath: null,
            activeStack,
            isRoot: true);
    }

    private DatabaseChangeLog LoadRecursive(
        string filePath,
        IResourceAccessor accessor,
        PropertySubstitutor properties,
        string? targetDbms,
        IReadOnlyList<string>? runtimeContexts,
        string? runtimeLabelFilter,
        string? inheritedContext,
        string? inheritedLabels,
        string? inheritedDbms,
        string? inheritedLogicalFilePath,
        HashSet<string> activeStack,
        bool isRoot)
    {
        var canonicalKey = NormalizeCycleKey(filePath);
        if (!activeStack.Add(canonicalKey))
        {
            throw new ChangeLogParseException($"Circular changelog include detected: '{filePath}'.", filePath);
        }

        try
        {
            if (!accessor.Exists(filePath))
            {
                throw new ChangeLogParseException($"ChangeLog file not found: '{filePath}'.", filePath);
            }

            var parser = FindParser(filePath)
                ?? throw new ChangeLogParseException($"No parser registered for changelog file '{filePath}'.", filePath);

            var rawContent = accessor.ReadAllText(filePath);
            var parsed = parser.Parse(filePath, rawContent, properties);

            // Process properties defined in this changelog before processing includes or re-parsing local substitutions
            var propsAdded = false;
            var fileLocalProps = properties;
            foreach (var prop in parsed.Properties)
            {
                if (!PropertyApplies(prop, targetDbms, runtimeContexts, runtimeLabelFilter))
                {
                    continue;
                }

                PropertySubstitutor targetScope;
                if (prop.Global)
                {
                    targetScope = properties;
                }
                else
                {
                    if (ReferenceEquals(fileLocalProps, properties))
                    {
                        fileLocalProps = properties.CreateChildScope();
                    }

                    targetScope = fileLocalProps;
                }

                if (!string.IsNullOrEmpty(prop.File))
                {
                    var propPath = accessor.ResolveRelativePath(filePath, prop.File);
                    if (accessor.Exists(propPath))
                    {
                        var propContent = accessor.ReadAllText(propPath);
                        var loaded = _propertiesParser.Parse(propContent);
                        targetScope.SetChangeLogProperties(loaded, overwriteExisting: false);
                        propsAdded = true;
                    }
                }
                else if (!string.IsNullOrEmpty(prop.Name) && prop.Value is not null)
                {
                    targetScope.SetChangeLogProperty(prop.Name, prop.Value, overwriteExisting: false);
                    propsAdded = true;
                }
            }

            if (propsAdded && rawContent.Contains("${", StringComparison.Ordinal))
            {
                parsed = parser.Parse(filePath, rawContent, fileLocalProps);
            }

            var effectiveFileContext = CombineContexts(inheritedContext, parsed.Context);
            var effectiveFileLabels = CombineLabels(inheritedLabels, parsed.Labels);
            var effectiveLogicalPath = inheritedLogicalFilePath ?? parsed.LogicalFilePath;

            var collectedChangeSets = new List<ChangeSet>();
            var collectedModifySql = new List<ModifySqlRule>(parsed.ModifySqlRules);

            // Local changesets in this file
            foreach (var cs in parsed.ChangeSets)
            {
                collectedChangeSets.Add(ApplyInheritance(
                    cs,
                    effectiveFileContext,
                    effectiveFileLabels,
                    inheritedDbms,
                    effectiveLogicalPath,
                    parsed.ModifySqlRules));
            }

            // Explicit <include> directives
            foreach (var inc in parsed.Includes)
            {
                if (!DbmsMatcher.Matches(inc.Dbms, targetDbms))
                {
                    continue;
                }

                var resolvedPath = inc.RelativeToChangelogFile
                    ? accessor.ResolveRelativePath(filePath, inc.File)
                    : inc.File;

                if (!accessor.Exists(resolvedPath))
                {
                    if (inc.ErrorIfMissing)
                    {
                        throw new ChangeLogParseException($"Included changelog file not found: '{inc.File}' (resolved to '{resolvedPath}').", filePath);
                    }

                    continue;
                }

                var child = LoadRecursive(
                    resolvedPath,
                    accessor,
                    fileLocalProps,
                    targetDbms,
                    runtimeContexts,
                    runtimeLabelFilter,
                    CombineContexts(effectiveFileContext, inc.Context),
                    CombineLabels(effectiveFileLabels, inc.Labels),
                    inc.Dbms ?? inheritedDbms,
                    inc.LogicalFilePath,
                    activeStack,
                    isRoot: false);

                collectedChangeSets.AddRange(child.ChangeSets);
                collectedModifySql.AddRange(child.ModifySqlRules);
            }

            // <includeAll> directives
            foreach (var incAll in parsed.IncludeAlls)
            {
                if (!DbmsMatcher.Matches(incAll.Dbms, targetDbms))
                {
                    continue;
                }

                var resolvedDir = incAll.RelativeToChangelogFile
                    ? accessor.ResolveRelativePath(filePath, incAll.Path)
                    : incAll.Path;

                var files = accessor.ListFiles(resolvedDir, recursive: true, incAll.MinDepth, incAll.MaxDepth)
                    .Where(f => MatchesEndsWithFilter(f, incAll.EndsWithFilter))
                    .Where(f => FindParser(f) is not null)
                    .OrderBy(static f => f, StringComparer.Ordinal)
                    .ToList();

                if (files.Count == 0 && incAll.ErrorIfMissingOrEmpty)
                {
                    throw new ChangeLogParseException(
                        $"includeAll directory '{incAll.Path}' (resolved to '{resolvedDir}') is missing or contains no matching changelog files.",
                        filePath);
                }

                var combinedContext = CombineContexts(effectiveFileContext, incAll.Context);
                var combinedLabels = CombineLabels(effectiveFileLabels, incAll.Labels);

                foreach (var childFile in files)
                {
                    var child = LoadRecursive(
                        childFile,
                        accessor,
                        fileLocalProps,
                        targetDbms,
                        runtimeContexts,
                        runtimeLabelFilter,
                        combinedContext,
                        combinedLabels,
                        incAll.Dbms ?? inheritedDbms,
                        inheritedLogicalFilePath: null,
                        activeStack,
                        isRoot: false);

                    collectedChangeSets.AddRange(child.ChangeSets);
                    collectedModifySql.AddRange(child.ModifySqlRules);
                }
            }

            return new DatabaseChangeLog
            {
                FilePath = parsed.FilePath,
                PhysicalFilePath = parsed.PhysicalFilePath,
                LogicalFilePath = isRoot ? parsed.LogicalFilePath : (effectiveLogicalPath ?? parsed.LogicalFilePath),
                ObjectQuotingStrategy = parsed.ObjectQuotingStrategy,
                Context = parsed.Context,
                Labels = parsed.Labels,
                Properties = parsed.Properties,
                Preconditions = parsed.Preconditions,
                ChangeSets = collectedChangeSets,
                Includes = parsed.Includes,
                IncludeAlls = parsed.IncludeAlls,
                ModifySqlRules = collectedModifySql
            };
        }
        finally
        {
            activeStack.Remove(canonicalKey);
        }
    }

    private IChangeLogParser? FindParser(string filePath)
    {
        foreach (var parser in _parsers)
        {
            if (parser.CanParse(filePath))
            {
                return parser;
            }
        }

        return null;
    }

    private static bool PropertyApplies(
        PropertyDefinition prop,
        string? targetDbms,
        IReadOnlyList<string>? runtimeContexts,
        string? runtimeLabelFilter)
    {
        if (!string.IsNullOrWhiteSpace(prop.Dbms) && !DbmsMatcher.Matches(prop.Dbms, targetDbms))
        {
            return false;
        }

        if (!string.IsNullOrWhiteSpace(prop.Context) && !ContextExpressionEvaluator.Matches(prop.Context, runtimeContexts))
        {
            return false;
        }

        if (!string.IsNullOrWhiteSpace(prop.Labels) && !LabelExpressionEvaluator.Matches(prop.Labels, runtimeLabelFilter))
        {
            return false;
        }

        return true;
    }

    private static ChangeSet ApplyInheritance(
        ChangeSet cs,
        string? inheritedContext,
        string? inheritedLabels,
        string? inheritedDbms,
        string? inheritedLogicalFilePath,
        IReadOnlyList<ModifySqlRule> fileModifySqlRules)
    {
        var context = CombineContexts(inheritedContext, cs.Context);
        var labels = CombineLabels(inheritedLabels, cs.Labels);
        var dbms = string.IsNullOrWhiteSpace(cs.Dbms) ? inheritedDbms : cs.Dbms;
        var logicalFilePath = string.IsNullOrWhiteSpace(cs.LogicalFilePath) ? inheritedLogicalFilePath : cs.LogicalFilePath;

        var modifySql = cs.ModifySqlRules;
        if (fileModifySqlRules.Count > 0)
        {
            var merged = new List<ModifySqlRule>(fileModifySqlRules.Count + cs.ModifySqlRules.Count);
            merged.AddRange(fileModifySqlRules);
            merged.AddRange(cs.ModifySqlRules);
            modifySql = merged;
        }

        return cs with
        {
            Context = context,
            Labels = labels,
            Dbms = dbms,
            LogicalFilePath = logicalFilePath,
            ModifySqlRules = modifySql
        };
    }

    private static string? CombineContexts(string? outer, string? inner)
    {
        var hasOuter = !string.IsNullOrWhiteSpace(outer);
        var hasInner = !string.IsNullOrWhiteSpace(inner);
        if (!hasOuter && !hasInner) return null;
        if (!hasOuter) return inner;
        if (!hasInner) return outer;
        return $"({outer}) AND ({inner})";
    }

    private static string? CombineLabels(string? outer, string? inner)
    {
        var hasOuter = !string.IsNullOrWhiteSpace(outer);
        var hasInner = !string.IsNullOrWhiteSpace(inner);
        if (!hasOuter && !hasInner) return null;
        if (!hasOuter) return inner;
        if (!hasInner) return outer;

        var parts = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var part in BooleanExpressionEvaluator.ParseTermList(outer))
        {
            if (seen.Add(part)) parts.Add(part);
        }

        foreach (var part in BooleanExpressionEvaluator.ParseTermList(inner))
        {
            if (seen.Add(part)) parts.Add(part);
        }

        return string.Join(',', parts);
    }

    private static bool MatchesEndsWithFilter(string filePath, string? endsWithFilter)
    {
        if (string.IsNullOrWhiteSpace(endsWithFilter))
        {
            return true;
        }

        return filePath.EndsWith(endsWithFilter, StringComparison.OrdinalIgnoreCase);
    }

    private static string NormalizeCycleKey(string path) =>
        path.Replace('\\', '/').Trim();
}
