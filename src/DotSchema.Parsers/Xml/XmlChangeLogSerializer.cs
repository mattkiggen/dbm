using System.Text;
using System.Xml;
using System.Xml.Linq;
using DotSchema.Core.Abstractions;
using DotSchema.Core.Changes;
using DotSchema.Core.Model;
using DotSchema.Core.Preconditions;
using DotSchema.Parsers.Common;

namespace DotSchema.Parsers.Xml;

public sealed class XmlChangeLogSerializer : IChangeLogSerializer
{
    public const string LiquibaseNamespace = "http://www.liquibase.org/xml/ns/dbchangelog";
    public const string SchemaInstanceNamespace = "http://www.w3.org/2001/XMLSchema-instance";
    public const string SchemaLocation =
        "http://www.liquibase.org/xml/ns/dbchangelog http://www.liquibase.org/xml/ns/dbchangelog/dbchangelog-latest.xsd";

    private static readonly XNamespace Ns = LiquibaseNamespace;
    private static readonly XNamespace Xsi = SchemaInstanceNamespace;
    private static readonly string[] Extensions = [".xml"];

    public string Format => "xml";
    public IReadOnlyList<string> SupportedExtensions => Extensions;

    public string Serialize(DatabaseChangeLog changeLog, IDatabaseDialect? dialect = null)
    {
        ArgumentNullException.ThrowIfNull(changeLog);

        var root = new XElement(Ns + "databaseChangeLog",
            new XAttribute(XNamespace.Xmlns + "xsi", SchemaInstanceNamespace),
            new XAttribute(Xsi + "schemaLocation", SchemaLocation));

        AddAttrIfNotEmpty(root, "logicalFilePath", changeLog.LogicalFilePath);
        if (changeLog.ObjectQuotingStrategy.HasValue)
        {
            root.Add(new XAttribute("objectQuotingStrategy", PreconditionModelCodec.FormatQuotingStrategy(changeLog.ObjectQuotingStrategy.Value)));
        }

        AddAttrIfNotEmpty(root, "contextFilter", changeLog.Context);
        AddAttrIfNotEmpty(root, "labels", changeLog.Labels);

        foreach (var prop in changeLog.Properties)
        {
            var el = new XElement(Ns + "property");
            AddAttrIfNotEmpty(el, "name", prop.Name);
            AddAttrIfNotEmpty(el, "value", prop.Value);
            AddAttrIfNotEmpty(el, "file", prop.File);
            AddAttrIfNotEmpty(el, "dbms", prop.Dbms);
            AddAttrIfNotEmpty(el, "context", prop.Context);
            AddAttrIfNotEmpty(el, "labels", prop.Labels);
            if (!prop.Global)
            {
                el.Add(new XAttribute("global", "false"));
            }

            root.Add(el);
        }

        if (changeLog.Preconditions is not null)
        {
            root.Add(SerializePreconditionSet(changeLog.Preconditions));
        }

        foreach (var inc in changeLog.Includes)
        {
            var el = new XElement(Ns + "include", new XAttribute("file", inc.File));
            AddBoolAttrIfDifferent(el, "relativeToChangelogFile", inc.RelativeToChangelogFile, false);
            AddAttrIfNotEmpty(el, "contextFilter", inc.Context);
            AddAttrIfNotEmpty(el, "labels", inc.Labels);
            AddAttrIfNotEmpty(el, "dbms", inc.Dbms);
            AddAttrIfNotEmpty(el, "logicalFilePath", inc.LogicalFilePath);
            AddBoolAttrIfDifferent(el, "errorIfMissing", inc.ErrorIfMissing, true);
            root.Add(el);
        }

        foreach (var incAll in changeLog.IncludeAlls)
        {
            var el = new XElement(Ns + "includeAll", new XAttribute("path", incAll.Path));
            AddBoolAttrIfDifferent(el, "relativeToChangelogFile", incAll.RelativeToChangelogFile, false);
            AddAttrIfNotEmpty(el, "contextFilter", incAll.Context);
            AddAttrIfNotEmpty(el, "labels", incAll.Labels);
            AddAttrIfNotEmpty(el, "dbms", incAll.Dbms);
            AddAttrIfNotEmpty(el, "resourceFilter", incAll.ResourceFilter);
            AddAttrIfNotEmpty(el, "resourceComparator", incAll.ResourceComparator);
            AddAttrIfNotEmpty(el, "endsWithFilter", incAll.EndsWithFilter);
            if (incAll.MinDepth.HasValue)
            {
                el.Add(new XAttribute("minDepth", incAll.MinDepth.Value));
            }

            if (incAll.MaxDepth.HasValue)
            {
                el.Add(new XAttribute("maxDepth", incAll.MaxDepth.Value));
            }

            AddBoolAttrIfDifferent(el, "errorIfMissingOrEmpty", incAll.ErrorIfMissingOrEmpty, true);
            root.Add(el);
        }

        foreach (var mod in changeLog.ModifySqlRules)
        {
            root.Add(SerializeModifySql(mod));
        }

        foreach (var cs in changeLog.ChangeSets)
        {
            root.Add(SerializeChangeSet(cs));
        }

        var doc = new XDocument(new XDeclaration("1.0", "UTF-8", null), root);
        using var sw = new Utf8StringWriter();
        using (var xw = XmlWriter.Create(sw, new XmlWriterSettings
        {
            Indent = true,
            IndentChars = "    ",
            Encoding = Encoding.UTF8,
            OmitXmlDeclaration = false
        }))
        {
            doc.Save(xw);
        }

        return sw.ToString();
    }

    private static XElement SerializeChangeSet(ChangeSet cs)
    {
        var el = new XElement(Ns + "changeSet",
            new XAttribute("id", cs.Id),
            new XAttribute("author", cs.Author));

        AddAttrIfNotEmpty(el, "logicalFilePath", cs.LogicalFilePath);
        AddAttrIfNotEmpty(el, "contextFilter", cs.Context);
        AddAttrIfNotEmpty(el, "labels", cs.Labels);
        AddAttrIfNotEmpty(el, "dbms", cs.Dbms);
        AddBoolAttrIfDifferent(el, "runAlways", cs.RunAlways, false);
        AddBoolAttrIfDifferent(el, "runOnChange", cs.RunOnChange, false);
        AddBoolAttrIfDifferent(el, "failOnError", cs.FailOnError, true);
        AddBoolAttrIfDifferent(el, "runInTransaction", cs.RunInTransaction, true);
        AddBoolAttrIfDifferent(el, "ignore", cs.Ignore, false);

        if (cs.OnValidationFail != OnValidationFail.Halt)
        {
            el.Add(new XAttribute("onValidationFail", cs.OnValidationFail == OnValidationFail.MarkRan ? "MARK_RAN" : "HALT"));
        }

        if (cs.RunOrder != RunOrder.Default)
        {
            el.Add(new XAttribute("runOrder", cs.RunOrder == RunOrder.First ? "first" : "last"));
        }

        if (cs.ObjectQuotingStrategy.HasValue)
        {
            el.Add(new XAttribute("objectQuotingStrategy", PreconditionModelCodec.FormatQuotingStrategy(cs.ObjectQuotingStrategy.Value)));
        }

        AddAttrIfNotEmpty(el, "created", cs.Created);
        AddAttrIfNotEmpty(el, "runWith", cs.RunWith);

        if (!string.IsNullOrEmpty(cs.Comment))
        {
            el.Add(new XElement(Ns + "comment", cs.Comment));
        }

        foreach (var vcs in cs.ValidCheckSums)
        {
            el.Add(new XElement(Ns + "validCheckSum", vcs));
        }

        if (cs.Preconditions is not null)
        {
            el.Add(SerializePreconditionSet(cs.Preconditions));
        }

        foreach (var change in cs.Changes)
        {
            el.Add(SerializeChange(change));
        }

        foreach (var rb in cs.Rollbacks)
        {
            el.Add(SerializeRollback(rb));
        }

        foreach (var mod in cs.ModifySqlRules)
        {
            el.Add(SerializeModifySql(mod));
        }

        return el;
    }

    private static XElement SerializePreconditionSet(PreconditionSet set)
    {
        var el = new XElement(Ns + "preConditions");
        if (set.OnFail != PreconditionOnFail.Halt)
        {
            el.Add(new XAttribute("onFail", PreconditionModelCodec.FormatOnFail(set.OnFail)));
        }

        if (set.OnError != PreconditionOnError.Halt)
        {
            el.Add(new XAttribute("onError", PreconditionModelCodec.FormatOnError(set.OnError)));
        }

        if (set.OnSqlOutput != PreconditionOnSqlOutput.Ignore)
        {
            el.Add(new XAttribute("onSqlOutput", PreconditionModelCodec.FormatOnSqlOutput(set.OnSqlOutput)));
        }

        AddAttrIfNotEmpty(el, "onFailMessage", set.OnFailMessage);
        AddAttrIfNotEmpty(el, "onErrorMessage", set.OnErrorMessage);

        foreach (var p in set.Preconditions)
        {
            el.Add(SerializePrecondition(p));
        }

        return el;
    }

    private static XElement SerializePrecondition(PreconditionBase precondition)
    {
        switch (precondition)
        {
            case AndPrecondition and:
                return new XElement(Ns + "and", and.Preconditions.Select(SerializePrecondition));
            case OrPrecondition or:
                return new XElement(Ns + "or", or.Preconditions.Select(SerializePrecondition));
            case NotPrecondition not:
                return new XElement(Ns + "not", not.Preconditions.Select(SerializePrecondition));
            case SqlCheckPrecondition sc:
                return new XElement(Ns + "sqlCheck", new XAttribute("expectedResult", sc.ExpectedResult), sc.Sql);
            default:
                var node = PreconditionModelCodec.ExportOne(precondition);
                return StructuredToXmlElement(precondition.Name, node, textPropName: null);
        }
    }

    private static XElement SerializeRollback(RollbackDefinition rb)
    {
        var el = new XElement(Ns + "rollback");
        AddBoolAttrIfDifferent(el, "splitStatements", rb.SplitStatements, true);
        AddBoolAttrIfDifferent(el, "stripComments", rb.StripComments, true);
        AddAttrIfNotEmpty(el, "endDelimiter", rb.EndDelimiter);

        if (rb.IsExplicitEmpty)
        {
            return el;
        }

        if (!string.IsNullOrEmpty(rb.ChangeSetId))
        {
            el.Add(new XAttribute("changeSetId", rb.ChangeSetId));
            AddAttrIfNotEmpty(el, "changeSetAuthor", rb.ChangeSetAuthor);
            AddAttrIfNotEmpty(el, "changeSetPath", rb.ChangeSetPath);
            return el;
        }

        if (rb.Changes.Count > 0)
        {
            foreach (var c in rb.Changes)
            {
                el.Add(SerializeChange(c));
            }
        }
        else if (!string.IsNullOrEmpty(rb.RawSql))
        {
            el.Value = rb.RawSql;
        }

        return el;
    }

    private static XElement SerializeModifySql(ModifySqlRule rule)
    {
        var el = new XElement(Ns + "modifySql");
        AddAttrIfNotEmpty(el, "dbms", rule.Dbms);
        AddAttrIfNotEmpty(el, "context", rule.Context);
        AddAttrIfNotEmpty(el, "labels", rule.Labels);
        AddBoolAttrIfDifferent(el, "applyToRollback", rule.ApplyToRollback, false);

        var opName = rule.Mode switch
        {
            ModifySqlMode.Append => "append",
            ModifySqlMode.Replace => "replace",
            ModifySqlMode.RegExpReplace => "regExpReplace",
            _ => "prepend"
        };

        var op = new XElement(Ns + opName);
        AddAttrIfNotEmpty(op, "value", rule.Value);
        AddAttrIfNotEmpty(op, "replace", rule.Replace);
        AddAttrIfNotEmpty(op, "with", rule.With);
        el.Add(op);
        return el;
    }

    private static XElement SerializeChange(ChangeBase change)
    {
        var textProp = change.ChangeName switch
        {
            "sql" => "sql",
            "createView" => "selectQuery",
            "createProcedure" => "procedureText",
            "createTrigger" => "triggerBody",
            "createFunction" => "functionBody",
            "createPackage" => "packageText",
            "createPackageBody" => "packageBodyText",
            "addCheckConstraint" => "constraintBody",
            "stop" => "message",
            "output" => "message",
            _ => null
        };

        var node = ChangeModelExporter.ExportChange(change);
        return StructuredToXmlElement(change.ChangeName, node, textProp);
    }

    private static XElement StructuredToXmlElement(string elementName, StructuredNode node, string? textPropName)
    {
        var el = new XElement(Ns + elementName);
        if (node.Kind != StructuredNodeKind.Object || node.Properties is null)
        {
            return el;
        }

        string? bodyText = null;
        var childElements = new List<XElement>();

        foreach (var kvp in node.Properties)
        {
            var key = kvp.Key;
            var val = kvp.Value;

            if (textPropName is not null && string.Equals(key, textPropName, StringComparison.OrdinalIgnoreCase))
            {
                bodyText = val.AsString();
                continue;
            }

            if (string.Equals(key, "columns", StringComparison.OrdinalIgnoreCase) && val.Kind == StructuredNodeKind.Array && val.Items is not null)
            {
                foreach (var item in val.Items)
                {
                    var colNode = item.GetProperty("column") ?? item;
                    childElements.Add(StructuredToXmlElement("column", colNode, null));
                }

                continue;
            }

            if (string.Equals(key, "params", StringComparison.OrdinalIgnoreCase) && val.Kind == StructuredNodeKind.Array && val.Items is not null)
            {
                foreach (var item in val.Items)
                {
                    var pNode = item.GetProperty("param") ?? item;
                    childElements.Add(StructuredToXmlElement("param", pNode, null));
                }

                continue;
            }

            if (string.Equals(key, "args", StringComparison.OrdinalIgnoreCase) && val.Kind == StructuredNodeKind.Array && val.Items is not null)
            {
                foreach (var item in val.Items)
                {
                    var aNode = item.GetProperty("arg") ?? item;
                    childElements.Add(StructuredToXmlElement("arg", aNode, null));
                }

                continue;
            }

            if (string.Equals(key, "whereParams", StringComparison.OrdinalIgnoreCase) && val.Kind == StructuredNodeKind.Array && val.Items is not null)
            {
                var wpEl = new XElement(Ns + "whereParams");
                foreach (var item in val.Items)
                {
                    var pNode = item.GetProperty("param") ?? item;
                    wpEl.Add(StructuredToXmlElement("param", pNode, null));
                }

                childElements.Add(wpEl);
                continue;
            }

            if (string.Equals(key, "constraints", StringComparison.OrdinalIgnoreCase) && val.Kind == StructuredNodeKind.Object)
            {
                childElements.Add(StructuredToXmlElement("constraints", val, null));
                continue;
            }

            if (string.Equals(key, "where", StringComparison.OrdinalIgnoreCase))
            {
                childElements.Add(new XElement(Ns + "where", val.AsString() ?? string.Empty));
                continue;
            }

            if (string.Equals(key, "comment", StringComparison.OrdinalIgnoreCase) && string.Equals(elementName, "sql", StringComparison.OrdinalIgnoreCase))
            {
                childElements.Add(new XElement(Ns + "comment", val.AsString() ?? string.Empty));
                continue;
            }

            if (val.Kind is StructuredNodeKind.Scalar or StructuredNodeKind.Bool or StructuredNodeKind.Number)
            {
                el.Add(new XAttribute(key, val.AsString() ?? string.Empty));
            }
        }

        if (bodyText is not null)
        {
            el.Add(new XText(bodyText));
        }

        foreach (var child in childElements)
        {
            el.Add(child);
        }

        return el;
    }

    private static void AddAttrIfNotEmpty(XElement el, string name, string? value)
    {
        if (!string.IsNullOrEmpty(value))
        {
            el.Add(new XAttribute(name, value));
        }
    }

    private static void AddBoolAttrIfDifferent(XElement el, string name, bool value, bool defaultValue)
    {
        if (value != defaultValue)
        {
            el.Add(new XAttribute(name, value ? "true" : "false"));
        }
    }

    private sealed class Utf8StringWriter : StringWriter
    {
        public override Encoding Encoding => Encoding.UTF8;
    }
}
