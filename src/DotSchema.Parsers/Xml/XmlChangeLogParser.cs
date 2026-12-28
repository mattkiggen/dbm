using System.Xml;
using System.Xml.Linq;
using DotSchema.Core.Abstractions;
using DotSchema.Core.Changes;
using DotSchema.Core.Exceptions;
using DotSchema.Core.Expressions;
using DotSchema.Core.Model;
using DotSchema.Core.Preconditions;
using DotSchema.Parsers.Common;

namespace DotSchema.Parsers.Xml;

public sealed class XmlChangeLogParser : IChangeLogParser
{
    private static readonly string[] Extensions = [".xml"];

    public IReadOnlyList<string> SupportedExtensions => Extensions;

    public bool CanParse(string filePath)
    {
        var ext = Path.GetExtension(filePath);
        return string.Equals(ext, ".xml", StringComparison.OrdinalIgnoreCase);
    }

    public DatabaseChangeLog Parse(string filePath, string content, PropertySubstitutor? properties = null)
    {
        XDocument doc;
        try
        {
            doc = XDocument.Parse(content, LoadOptions.SetLineInfo);
        }
        catch (XmlException ex)
        {
            throw new ChangeLogParseException($"Invalid XML: {ex.Message}", filePath, ex.LineNumber, ex);
        }

        var root = doc.Root;
        if (root is null || !string.Equals(root.Name.LocalName, "databaseChangeLog", StringComparison.OrdinalIgnoreCase))
        {
            throw new ChangeLogParseException("Root XML element must be <databaseChangeLog>.", filePath, GetLine(root));
        }

        var logicalFilePath = GetAttr(root, "logicalFilePath", properties);
        var oqsText = GetAttr(root, "objectQuotingStrategy", properties);
        ObjectQuotingStrategy? oqs = string.IsNullOrWhiteSpace(oqsText)
            ? null
            : ExecTypeExtensions.ParseObjectQuotingStrategy(oqsText);
        var context = GetAttr(root, "contextFilter", properties) ?? GetAttr(root, "context", properties);
        var labels = GetAttr(root, "labels", properties);

        var propsList = new List<PropertyDefinition>();
        PreconditionSet? preconditions = null;
        var includes = new List<IncludeDirective>();
        var includeAlls = new List<IncludeAllDirective>();
        var modifySqlRules = new List<ModifySqlRule>();
        var changeSets = new List<ChangeSet>();

        foreach (var child in root.Elements())
        {
            switch (child.Name.LocalName.ToLowerInvariant())
            {
                case "property":
                    propsList.Add(ChangeModelMapper.ParseProperty(ElementToStructured(child), properties));
                    break;
                case "preconditions":
                    preconditions = ParsePreconditionSet(child, filePath, properties);
                    break;
                case "include":
                    includes.Add(ChangeModelMapper.ParseInclude(ElementToStructured(child), filePath, properties));
                    break;
                case "includeall":
                    includeAlls.Add(ChangeModelMapper.ParseIncludeAll(ElementToStructured(child), filePath, properties));
                    break;
                case "modifysql":
                    modifySqlRules.AddRange(ParseModifySql(child, filePath, properties));
                    break;
                case "changeset":
                    changeSets.Add(ParseChangeSet(child, filePath, logicalFilePath, properties));
                    break;
                default:
                    throw new ChangeLogParseException(
                        $"Unknown <databaseChangeLog> child element <{child.Name.LocalName}>.",
                        filePath,
                        GetLine(child));
            }
        }

        return new DatabaseChangeLog
        {
            FilePath = filePath,
            PhysicalFilePath = filePath,
            LogicalFilePath = logicalFilePath,
            ObjectQuotingStrategy = oqs,
            Context = context,
            Labels = labels,
            Properties = propsList,
            Preconditions = preconditions,
            Includes = includes,
            IncludeAlls = includeAlls,
            ModifySqlRules = modifySqlRules,
            ChangeSets = changeSets
        };
    }

    private static ChangeSet ParseChangeSet(XElement el, string filePath, string? changeLogLogicalFilePath, PropertySubstitutor? props)
    {
        var line = GetLine(el);
        var id = GetAttr(el, "id", props)
            ?? throw new ChangeLogParseException("Missing required attribute 'id' on <changeSet>.", filePath, line);
        var author = GetAttr(el, "author", props)
            ?? throw new ChangeLogParseException("Missing required attribute 'author' on <changeSet>.", filePath, line);

        var logicalFilePath = GetAttr(el, "logicalFilePath", props) ?? changeLogLogicalFilePath;
        var oqsText = GetAttr(el, "objectQuotingStrategy", props);
        ObjectQuotingStrategy? oqs = string.IsNullOrWhiteSpace(oqsText)
            ? null
            : ExecTypeExtensions.ParseObjectQuotingStrategy(oqsText);

        string? comment = null;
        var validCheckSums = new List<string>();
        PreconditionSet? preconditions = null;
        var changes = new List<ChangeBase>();
        var rollbacks = new List<RollbackDefinition>();
        var modifySqlRules = new List<ModifySqlRule>();

        foreach (var child in el.Elements())
        {
            switch (child.Name.LocalName.ToLowerInvariant())
            {
                case "comment":
                    comment = Substitute(child.Value, props)?.Trim();
                    break;
                case "validchecksum":
                    var vcs = Substitute(child.Value, props)?.Trim();
                    if (!string.IsNullOrEmpty(vcs))
                    {
                        validCheckSums.Add(vcs);
                    }

                    break;
                case "preconditions":
                    preconditions = ParsePreconditionSet(child, filePath, props);
                    break;
                case "rollback":
                    rollbacks.Add(ParseRollback(child, filePath, props));
                    break;
                case "modifysql":
                    modifySqlRules.AddRange(ParseModifySql(child, filePath, props));
                    break;
                default:
                    changes.Add(ChangeModelMapper.ParseChange(child.Name.LocalName, ElementToStructured(child), filePath, props));
                    break;
            }
        }

        return new ChangeSet
        {
            Id = id,
            Author = author,
            FilePath = filePath,
            PhysicalFilePath = filePath,
            LogicalFilePath = logicalFilePath,
            Context = GetAttr(el, "contextFilter", props) ?? GetAttr(el, "context", props),
            Labels = GetAttr(el, "labels", props),
            Dbms = GetAttr(el, "dbms", props),
            Comment = comment,
            RunAlways = GetBoolAttr(el, "runAlways", false, props),
            RunOnChange = GetBoolAttr(el, "runOnChange", false, props),
            FailOnError = GetBoolAttr(el, "failOnError", true, props),
            RunInTransaction = GetBoolAttr(el, "runInTransaction", true, props),
            Ignore = GetBoolAttr(el, "ignore", false, props),
            OnValidationFail = ChangeModelMapper.ParseOnValidationFail(GetAttr(el, "onValidationFail", props)),
            RunOrder = ChangeModelMapper.ParseRunOrder(GetAttr(el, "runOrder", props)),
            ObjectQuotingStrategy = oqs,
            Created = GetAttr(el, "created", props),
            RunWith = GetAttr(el, "runWith", props),
            ValidCheckSums = validCheckSums,
            Preconditions = preconditions,
            Changes = changes,
            Rollbacks = rollbacks,
            ModifySqlRules = modifySqlRules
        };
    }

    private static PreconditionSet ParsePreconditionSet(XElement el, string filePath, PropertySubstitutor? props)
    {
        var items = new List<PreconditionBase>();
        foreach (var child in el.Elements())
        {
            items.Add(ParsePrecondition(child, filePath, props));
        }

        return new PreconditionSet
        {
            OnFail = PreconditionActionParser.ParseOnFail(GetAttr(el, "onFail", props)),
            OnError = PreconditionActionParser.ParseOnError(GetAttr(el, "onError", props)),
            OnSqlOutput = PreconditionActionParser.ParseOnSqlOutput(GetAttr(el, "onSqlOutput", props)),
            OnFailMessage = GetAttr(el, "onFailMessage", props),
            OnErrorMessage = GetAttr(el, "onErrorMessage", props),
            Preconditions = items
        };
    }

    private static PreconditionBase ParsePrecondition(XElement el, string filePath, PropertySubstitutor? props)
    {
        var name = el.Name.LocalName;
        var lower = name.ToLowerInvariant();
        if (lower is "and" or "or" or "not")
        {
            var children = new List<PreconditionBase>();
            foreach (var child in el.Elements())
            {
                children.Add(ParsePrecondition(child, filePath, props));
            }

            return lower switch
            {
                "and" => new AndPrecondition { Preconditions = children },
                "or" => new OrPrecondition { Preconditions = children },
                _ => new NotPrecondition { Preconditions = children }
            };
        }

        return PreconditionModelCodec.ParseOne(name, ElementToStructured(el), filePath, props);
    }

    private static RollbackDefinition ParseRollback(XElement el, string filePath, PropertySubstitutor? props)
    {
        var csId = GetAttr(el, "changeSetId", props);
        var csAuthor = GetAttr(el, "changeSetAuthor", props);
        var csPath = GetAttr(el, "changeSetPath", props);
        var splitStatements = GetBoolAttr(el, "splitStatements", true, props);
        var stripComments = GetBoolAttr(el, "stripComments", true, props);
        var endDelimiter = GetAttr(el, "endDelimiter", props);

        if (!string.IsNullOrEmpty(csId))
        {
            return new RollbackDefinition
            {
                ChangeSetId = csId,
                ChangeSetAuthor = csAuthor,
                ChangeSetPath = csPath,
                SplitStatements = splitStatements,
                StripComments = stripComments,
                EndDelimiter = endDelimiter
            };
        }

        var changes = new List<ChangeBase>();
        foreach (var child in el.Elements())
        {
            changes.Add(ChangeModelMapper.ParseChange(child.Name.LocalName, ElementToStructured(child), filePath, props));
        }

        var text = ExtractDirectText(el);
        var trimmed = string.IsNullOrWhiteSpace(text) ? null : Substitute(text.Trim(), props);

        if (changes.Count == 0 && trimmed is null)
        {
            return new RollbackDefinition
            {
                IsExplicitEmpty = true,
                SplitStatements = splitStatements,
                StripComments = stripComments,
                EndDelimiter = endDelimiter
            };
        }

        return new RollbackDefinition
        {
            Changes = changes,
            RawSql = trimmed,
            SplitStatements = splitStatements,
            StripComments = stripComments,
            EndDelimiter = endDelimiter
        };
    }

    private static List<ModifySqlRule> ParseModifySql(XElement el, string filePath, PropertySubstitutor? props)
    {
        var dbms = GetAttr(el, "dbms", props);
        var context = GetAttr(el, "contextFilter", props) ?? GetAttr(el, "context", props);
        var labels = GetAttr(el, "labels", props);
        var applyToRollback = GetBoolAttr(el, "applyToRollback", false, props);
        var rules = new List<ModifySqlRule>();

        foreach (var child in el.Elements())
        {
            var mode = ChangeModelMapper.ParseModifySqlMode(child.Name.LocalName);
            rules.Add(new ModifySqlRule
            {
                Mode = mode,
                Value = GetAttr(child, "value", props),
                Replace = GetAttr(child, "replace", props),
                With = GetAttr(child, "with", props),
                Dbms = GetAttr(child, "dbms", props) ?? dbms,
                Context = GetAttr(child, "contextFilter", props) ?? GetAttr(child, "context", props) ?? context,
                Labels = GetAttr(child, "labels", props) ?? labels,
                ApplyToRollback = GetBoolAttr(child, "applyToRollback", applyToRollback, props)
            });
        }

        return rules;
    }

    private static StructuredNode ElementToStructured(XElement el)
    {
        var line = GetLine(el) ?? 0;
        var props = new List<KeyValuePair<string, StructuredNode>>();

        foreach (var attr in el.Attributes())
        {
            if (attr.IsNamespaceDeclaration)
            {
                continue;
            }

            props.Add(new KeyValuePair<string, StructuredNode>(attr.Name.LocalName, StructuredNode.Scalar(attr.Value, line)));
        }

        var columns = new List<StructuredNode>();
        var paramsList = new List<StructuredNode>();
        var argsList = new List<StructuredNode>();
        var whereParams = new List<StructuredNode>();
        var childGroups = new Dictionary<string, List<StructuredNode>>(StringComparer.OrdinalIgnoreCase);

        foreach (var child in el.Elements())
        {
            var localName = child.Name.LocalName;
            switch (localName.ToLowerInvariant())
            {
                case "column":
                    columns.Add(StructuredNode.Object([new KeyValuePair<string, StructuredNode>("column", ElementToStructured(child))], GetLine(child) ?? 0));
                    break;
                case "param":
                    paramsList.Add(StructuredNode.Object([new KeyValuePair<string, StructuredNode>("param", ElementToStructured(child))], GetLine(child) ?? 0));
                    break;
                case "arg":
                    argsList.Add(StructuredNode.Object([new KeyValuePair<string, StructuredNode>("arg", ElementToStructured(child))], GetLine(child) ?? 0));
                    break;
                case "whereparams":
                    foreach (var wp in child.Elements())
                    {
                        whereParams.Add(StructuredNode.Object([new KeyValuePair<string, StructuredNode>("param", ElementToStructured(wp))], GetLine(wp) ?? 0));
                    }

                    break;
                case "where":
                    props.Add(new KeyValuePair<string, StructuredNode>("where", StructuredNode.Scalar(child.Value, GetLine(child) ?? 0)));
                    break;
                case "comment":
                    props.Add(new KeyValuePair<string, StructuredNode>("comment", StructuredNode.Scalar(child.Value, GetLine(child) ?? 0)));
                    break;
                case "constraints":
                    props.Add(new KeyValuePair<string, StructuredNode>("constraints", ElementToStructured(child)));
                    break;
                default:
                    if (!childGroups.TryGetValue(localName, out var list))
                    {
                        list = [];
                        childGroups[localName] = list;
                    }

                    list.Add(ElementToStructured(child));
                    break;
            }
        }

        if (columns.Count > 0)
        {
            props.Add(new KeyValuePair<string, StructuredNode>("columns", StructuredNode.Array(columns, line)));
        }

        if (paramsList.Count > 0)
        {
            props.Add(new KeyValuePair<string, StructuredNode>("params", StructuredNode.Array(paramsList, line)));
        }

        if (argsList.Count > 0)
        {
            props.Add(new KeyValuePair<string, StructuredNode>("args", StructuredNode.Array(argsList, line)));
        }

        if (whereParams.Count > 0)
        {
            props.Add(new KeyValuePair<string, StructuredNode>("whereParams", StructuredNode.Array(whereParams, line)));
        }

        foreach (var kvp in childGroups)
        {
            if (kvp.Value.Count == 1)
            {
                props.Add(new KeyValuePair<string, StructuredNode>(kvp.Key, kvp.Value[0]));
            }
            else
            {
                props.Add(new KeyValuePair<string, StructuredNode>(kvp.Key, StructuredNode.Array(kvp.Value, line)));
            }
        }

        var directText = ExtractDirectText(el);
        if (!string.IsNullOrWhiteSpace(directText))
        {
            props.Add(new KeyValuePair<string, StructuredNode>("text", StructuredNode.Scalar(directText.Trim(), line)));
        }

        return StructuredNode.Object(props, line);
    }

    private static string ExtractDirectText(XElement el)
    {
        var parts = el.Nodes()
            .Where(static n => n is XText or XCData)
            .Select(static n => n is XCData c ? c.Value : ((XText)n).Value);
        return string.Concat(parts);
    }

    private static string? GetAttr(XElement el, string localName, PropertySubstitutor? props)
    {
        foreach (var attr in el.Attributes())
        {
            if (string.Equals(attr.Name.LocalName, localName, StringComparison.OrdinalIgnoreCase))
            {
                return Substitute(attr.Value, props);
            }
        }

        return null;
    }

    private static bool GetBoolAttr(XElement el, string localName, bool defaultValue, PropertySubstitutor? props)
    {
        var val = GetAttr(el, localName, props);
        return StructuredNode.ParseBoolString(val) ?? defaultValue;
    }

    private static string? Substitute(string? value, PropertySubstitutor? props) =>
        props is not null ? props.Substitute(value) : value;

    private static int? GetLine(XObject? obj) =>
        obj is IXmlLineInfo info && info.HasLineInfo() ? info.LineNumber : null;
}
