using System.Globalization;
using System.Text;
using System.Xml;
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
    private const string XmlnsNamespace = "http://www.w3.org/2000/xmlns/";
    private static readonly string[] Extensions = [".xml"];

    private static readonly XmlReaderSettings ReaderSettings = new()
    {
        IgnoreComments = true,
        IgnoreProcessingInstructions = true,
        DtdProcessing = DtdProcessing.Prohibit,
        XmlResolver = null
    };

    public IReadOnlyList<string> SupportedExtensions => Extensions;

    public bool CanParse(string filePath)
    {
        var ext = Path.GetExtension(filePath);
        return string.Equals(ext, ".xml", StringComparison.OrdinalIgnoreCase);
    }

    public DatabaseChangeLog Parse(string filePath, string content, PropertySubstitutor? properties = null)
    {
        try
        {
            using var stringReader = new StringReader(content ?? string.Empty);
            using var reader = XmlReader.Create(stringReader, ReaderSettings);
            var lineInfo = reader as IXmlLineInfo;
            var textSb = new StringBuilder(128);

            if (!MoveToRootElement(reader))
            {
                throw new ChangeLogParseException("Root XML element must be <databaseChangeLog>.", filePath, GetLine(lineInfo));
            }

            if (!string.Equals(reader.LocalName, "databaseChangeLog", StringComparison.OrdinalIgnoreCase))
            {
                throw new ChangeLogParseException("Root XML element must be <databaseChangeLog>.", filePath, GetLine(lineInfo));
            }

            string? logicalFilePath = null;
            string? oqsText = null;
            string? contextFilter = null;
            string? context = null;
            string? labels = null;

            if (reader.HasAttributes)
            {
                while (reader.MoveToNextAttribute())
                {
                    if (reader.NamespaceURI == XmlnsNamespace)
                    {
                        continue;
                    }

                    var name = reader.LocalName;
                    switch (name)
                    {
                        case "logicalFilePath":
                            logicalFilePath = Substitute(reader.Value, properties);
                            break;
                        case "objectQuotingStrategy":
                            oqsText = Substitute(reader.Value, properties);
                            break;
                        case "contextFilter":
                            contextFilter = Substitute(reader.Value, properties);
                            break;
                        case "context":
                            context = Substitute(reader.Value, properties);
                            break;
                        case "labels":
                            labels = Substitute(reader.Value, properties);
                            break;
                        default:
                            if (string.Equals(name, "logicalFilePath", StringComparison.OrdinalIgnoreCase))
                                logicalFilePath = Substitute(reader.Value, properties);
                            else if (string.Equals(name, "objectQuotingStrategy", StringComparison.OrdinalIgnoreCase))
                                oqsText = Substitute(reader.Value, properties);
                            else if (string.Equals(name, "contextFilter", StringComparison.OrdinalIgnoreCase))
                                contextFilter = Substitute(reader.Value, properties);
                            else if (string.Equals(name, "context", StringComparison.OrdinalIgnoreCase))
                                context = Substitute(reader.Value, properties);
                            else if (string.Equals(name, "labels", StringComparison.OrdinalIgnoreCase))
                                labels = Substitute(reader.Value, properties);
                            break;
                    }
                }

                reader.MoveToElement();
            }

            ObjectQuotingStrategy? oqs = string.IsNullOrWhiteSpace(oqsText)
                ? null
                : ExecTypeExtensions.ParseObjectQuotingStrategy(oqsText);

            List<PropertyDefinition>? propsList = null;
            PreconditionSet? preconditions = null;
            List<IncludeDirective>? includes = null;
            List<IncludeAllDirective>? includeAlls = null;
            List<ModifySqlRule>? modifySqlRules = null;
            var estimatedCs = Math.Clamp((content?.Length ?? 0) / 360, 4, 500_000);
            var changeSets = new List<ChangeSet>(estimatedCs);

            if (!reader.IsEmptyElement)
            {
                var rootDepth = reader.Depth;
                while (reader.Read())
                {
                    if (reader.NodeType == XmlNodeType.Element)
                    {
                        var childName = reader.LocalName;
                        switch (childName)
                        {
                            case "changeSet":
                                changeSets.Add(ParseChangeSet(reader, lineInfo, filePath, logicalFilePath, properties, textSb));
                                break;
                            case "property":
                                (propsList ??= []).Add(ChangeModelMapper.ParseProperty(ReadElementAsStructured(reader, lineInfo), properties));
                                break;
                            case "preConditions":
                                preconditions = ParsePreconditionSet(reader, lineInfo, filePath, properties);
                                break;
                            case "include":
                                (includes ??= []).Add(ChangeModelMapper.ParseInclude(ReadElementAsStructured(reader, lineInfo), filePath, properties));
                                break;
                            case "includeAll":
                                (includeAlls ??= []).Add(ChangeModelMapper.ParseIncludeAll(ReadElementAsStructured(reader, lineInfo), filePath, properties));
                                break;
                            case "modifySql":
                                ParseModifySqlInto(reader, lineInfo, properties, modifySqlRules ??= []);
                                break;
                            default:
                                if (string.Equals(childName, "changeSet", StringComparison.OrdinalIgnoreCase))
                                    changeSets.Add(ParseChangeSet(reader, lineInfo, filePath, logicalFilePath, properties, textSb));
                                else if (string.Equals(childName, "property", StringComparison.OrdinalIgnoreCase))
                                    (propsList ??= []).Add(ChangeModelMapper.ParseProperty(ReadElementAsStructured(reader, lineInfo), properties));
                                else if (string.Equals(childName, "preConditions", StringComparison.OrdinalIgnoreCase))
                                    preconditions = ParsePreconditionSet(reader, lineInfo, filePath, properties);
                                else if (string.Equals(childName, "include", StringComparison.OrdinalIgnoreCase))
                                    (includes ??= []).Add(ChangeModelMapper.ParseInclude(ReadElementAsStructured(reader, lineInfo), filePath, properties));
                                else if (string.Equals(childName, "includeAll", StringComparison.OrdinalIgnoreCase))
                                    (includeAlls ??= []).Add(ChangeModelMapper.ParseIncludeAll(ReadElementAsStructured(reader, lineInfo), filePath, properties));
                                else if (string.Equals(childName, "modifySql", StringComparison.OrdinalIgnoreCase))
                                    ParseModifySqlInto(reader, lineInfo, properties, modifySqlRules ??= []);
                                else
                                    throw new ChangeLogParseException(
                                        $"Unknown <databaseChangeLog> child element <{childName}>.",
                                        filePath,
                                        GetLine(lineInfo));
                                break;
                        }
                    }
                    else if (reader.NodeType == XmlNodeType.EndElement && reader.Depth == rootDepth)
                    {
                        break;
                    }
                }
            }

            return new DatabaseChangeLog
            {
                FilePath = filePath,
                PhysicalFilePath = filePath,
                LogicalFilePath = logicalFilePath,
                ObjectQuotingStrategy = oqs,
                Context = contextFilter ?? context,
                Labels = labels,
                Properties = propsList ?? (IReadOnlyList<PropertyDefinition>)[],
                Preconditions = preconditions,
                Includes = includes ?? (IReadOnlyList<IncludeDirective>)[],
                IncludeAlls = includeAlls ?? (IReadOnlyList<IncludeAllDirective>)[],
                ModifySqlRules = modifySqlRules ?? (IReadOnlyList<ModifySqlRule>)[],
                ChangeSets = changeSets
            };
        }
        catch (XmlException ex)
        {
            throw new ChangeLogParseException($"Invalid XML: {ex.Message}", filePath, ex.LineNumber, ex);
        }
    }

    private static bool MoveToRootElement(XmlReader reader)
    {
        while (reader.Read())
        {
            if (reader.NodeType == XmlNodeType.Element)
            {
                return true;
            }
        }

        return false;
    }

    private static ChangeSet ParseChangeSet(
        XmlReader reader,
        IXmlLineInfo? lineInfo,
        string filePath,
        string? changeLogLogicalFilePath,
        PropertySubstitutor? props,
        StringBuilder textSb)
    {
        var line = GetLine(lineInfo);
        string? id = null;
        string? author = null;
        string? logicalFilePath = null;
        string? oqsText = null;
        string? contextFilter = null;
        string? context = null;
        string? labels = null;
        string? dbms = null;
        var runAlways = false;
        var runOnChange = false;
        var failOnError = true;
        var runInTransaction = true;
        var ignore = false;
        var onValidationFail = OnValidationFail.Halt;
        var runOrder = RunOrder.Default;
        string? created = null;
        string? runWith = null;

        if (reader.HasAttributes)
        {
            while (reader.MoveToNextAttribute())
            {
                if (reader.NamespaceURI == XmlnsNamespace)
                {
                    continue;
                }

                var name = reader.LocalName;
                switch (name)
                {
                    case "id": id = Substitute(reader.Value, props); break;
                    case "author": author = Substitute(reader.Value, props); break;
                    case "logicalFilePath": logicalFilePath = Substitute(reader.Value, props); break;
                    case "objectQuotingStrategy": oqsText = Substitute(reader.Value, props); break;
                    case "contextFilter": contextFilter = Substitute(reader.Value, props); break;
                    case "context": context = Substitute(reader.Value, props); break;
                    case "labels": labels = Substitute(reader.Value, props); break;
                    case "dbms": dbms = Substitute(reader.Value, props); break;
                    case "runAlways": runAlways = ParseBool(reader.Value, props, false); break;
                    case "runOnChange": runOnChange = ParseBool(reader.Value, props, false); break;
                    case "failOnError": failOnError = ParseBool(reader.Value, props, true); break;
                    case "runInTransaction": runInTransaction = ParseBool(reader.Value, props, true); break;
                    case "ignore": ignore = ParseBool(reader.Value, props, false); break;
                    case "onValidationFail": onValidationFail = ParseOnValidationFail(reader.Value, props); break;
                    case "runOrder": runOrder = ParseRunOrder(reader.Value, props); break;
                    case "created": created = Substitute(reader.Value, props); break;
                    case "runWith": runWith = Substitute(reader.Value, props); break;
                    default:
                        if (string.Equals(name, "id", StringComparison.OrdinalIgnoreCase)) id = Substitute(reader.Value, props);
                        else if (string.Equals(name, "author", StringComparison.OrdinalIgnoreCase)) author = Substitute(reader.Value, props);
                        else if (string.Equals(name, "logicalFilePath", StringComparison.OrdinalIgnoreCase)) logicalFilePath = Substitute(reader.Value, props);
                        else if (string.Equals(name, "objectQuotingStrategy", StringComparison.OrdinalIgnoreCase)) oqsText = Substitute(reader.Value, props);
                        else if (string.Equals(name, "contextFilter", StringComparison.OrdinalIgnoreCase)) contextFilter = Substitute(reader.Value, props);
                        else if (string.Equals(name, "context", StringComparison.OrdinalIgnoreCase)) context = Substitute(reader.Value, props);
                        else if (string.Equals(name, "labels", StringComparison.OrdinalIgnoreCase)) labels = Substitute(reader.Value, props);
                        else if (string.Equals(name, "dbms", StringComparison.OrdinalIgnoreCase)) dbms = Substitute(reader.Value, props);
                        else if (string.Equals(name, "runAlways", StringComparison.OrdinalIgnoreCase)) runAlways = ParseBool(reader.Value, props, false);
                        else if (string.Equals(name, "runOnChange", StringComparison.OrdinalIgnoreCase)) runOnChange = ParseBool(reader.Value, props, false);
                        else if (string.Equals(name, "failOnError", StringComparison.OrdinalIgnoreCase)) failOnError = ParseBool(reader.Value, props, true);
                        else if (string.Equals(name, "runInTransaction", StringComparison.OrdinalIgnoreCase)) runInTransaction = ParseBool(reader.Value, props, true);
                        else if (string.Equals(name, "ignore", StringComparison.OrdinalIgnoreCase)) ignore = ParseBool(reader.Value, props, false);
                        else if (string.Equals(name, "onValidationFail", StringComparison.OrdinalIgnoreCase)) onValidationFail = ParseOnValidationFail(reader.Value, props);
                        else if (string.Equals(name, "runOrder", StringComparison.OrdinalIgnoreCase)) runOrder = ParseRunOrder(reader.Value, props);
                        else if (string.Equals(name, "created", StringComparison.OrdinalIgnoreCase)) created = Substitute(reader.Value, props);
                        else if (string.Equals(name, "runWith", StringComparison.OrdinalIgnoreCase)) runWith = Substitute(reader.Value, props);
                        break;
                }
            }

            reader.MoveToElement();
        }

        if (id is null)
        {
            throw new ChangeLogParseException("Missing required attribute 'id' on <changeSet>.", filePath, line);
        }

        if (author is null)
        {
            throw new ChangeLogParseException("Missing required attribute 'author' on <changeSet>.", filePath, line);
        }

        ObjectQuotingStrategy? oqs = string.IsNullOrWhiteSpace(oqsText)
            ? null
            : ExecTypeExtensions.ParseObjectQuotingStrategy(oqsText);

        string? comment = null;
        List<string>? validCheckSums = null;
        PreconditionSet? preconditions = null;
        ChangeBase? singleChange = null;
        List<ChangeBase>? changesList = null;
        List<RollbackDefinition>? rollbacks = null;
        List<ModifySqlRule>? modifySqlRules = null;

        if (!reader.IsEmptyElement)
        {
            var depth = reader.Depth;
            while (reader.Read())
            {
                if (reader.NodeType == XmlNodeType.Element)
                {
                    var childName = reader.LocalName;
                    switch (childName)
                    {
                        case "comment":
                            comment = ReadElementText(reader, textSb, props);
                            break;
                        case "validCheckSum":
                        {
                            var vcs = ReadElementText(reader, textSb, props);
                            if (!string.IsNullOrEmpty(vcs))
                            {
                                (validCheckSums ??= []).Add(vcs);
                            }

                            break;
                        }
                        case "preConditions":
                            preconditions = ParsePreconditionSet(reader, lineInfo, filePath, props);
                            break;
                        case "rollback":
                            (rollbacks ??= []).Add(ParseRollback(reader, lineInfo, filePath, props, textSb));
                            break;
                        case "modifySql":
                            ParseModifySqlInto(reader, lineInfo, props, modifySqlRules ??= []);
                            break;
                        default:
                            if (string.Equals(childName, "comment", StringComparison.OrdinalIgnoreCase))
                            {
                                comment = ReadElementText(reader, textSb, props);
                            }
                            else if (string.Equals(childName, "validCheckSum", StringComparison.OrdinalIgnoreCase))
                            {
                                var vcs = ReadElementText(reader, textSb, props);
                                if (!string.IsNullOrEmpty(vcs))
                                {
                                    (validCheckSums ??= []).Add(vcs);
                                }
                            }
                            else if (string.Equals(childName, "preConditions", StringComparison.OrdinalIgnoreCase))
                            {
                                preconditions = ParsePreconditionSet(reader, lineInfo, filePath, props);
                            }
                            else if (string.Equals(childName, "rollback", StringComparison.OrdinalIgnoreCase))
                            {
                                (rollbacks ??= []).Add(ParseRollback(reader, lineInfo, filePath, props, textSb));
                            }
                            else if (string.Equals(childName, "modifySql", StringComparison.OrdinalIgnoreCase))
                            {
                                ParseModifySqlInto(reader, lineInfo, props, modifySqlRules ??= []);
                            }
                            else
                            {
                                var change = ParseChangeElement(reader, childName, lineInfo, filePath, props, textSb);
                                if (changesList is not null)
                                {
                                    changesList.Add(change);
                                }
                                else if (singleChange is null)
                                {
                                    singleChange = change;
                                }
                                else
                                {
                                    changesList = [singleChange, change];
                                    singleChange = null;
                                }
                            }

                            break;
                    }
                }
                else if (reader.NodeType == XmlNodeType.EndElement && reader.Depth == depth)
                {
                    break;
                }
            }
        }

        IReadOnlyList<ChangeBase> changes = changesList is not null
            ? changesList
            : singleChange is not null
                ? [singleChange]
                : [];

        return new ChangeSet
        {
            Id = id,
            Author = author,
            FilePath = filePath,
            PhysicalFilePath = filePath,
            LogicalFilePath = logicalFilePath ?? changeLogLogicalFilePath,
            Context = contextFilter ?? context,
            Labels = labels,
            Dbms = dbms,
            Comment = comment,
            RunAlways = runAlways,
            RunOnChange = runOnChange,
            FailOnError = failOnError,
            RunInTransaction = runInTransaction,
            Ignore = ignore,
            OnValidationFail = onValidationFail,
            RunOrder = runOrder,
            ObjectQuotingStrategy = oqs,
            Created = created,
            RunWith = runWith,
            ValidCheckSums = validCheckSums ?? (IReadOnlyList<string>)[],
            Preconditions = preconditions,
            Changes = changes,
            Rollbacks = rollbacks ?? (IReadOnlyList<RollbackDefinition>)[],
            ModifySqlRules = modifySqlRules ?? (IReadOnlyList<ModifySqlRule>)[]
        };
    }

    private static ChangeBase ParseChangeElement(
        XmlReader reader,
        string localName,
        IXmlLineInfo? lineInfo,
        string filePath,
        PropertySubstitutor? props,
        StringBuilder textSb)
    {
        return localName switch
        {
            "createTable" => ParseCreateTable(reader, lineInfo, filePath, props),
            "addColumn" => ParseAddColumn(reader, lineInfo, filePath, props),
            "createIndex" => ParseCreateIndex(reader, lineInfo, filePath, props),
            "insert" => ParseInsert(reader, lineInfo, filePath, props),
            "sql" => ParseSql(reader, textSb, props),
            _ => ChangeModelMapper.ParseChange(localName, ReadElementAsStructured(reader, lineInfo), filePath, props)
        };
    }

    private static CreateTableChange ParseCreateTable(XmlReader reader, IXmlLineInfo? lineInfo, string filePath, PropertySubstitutor? props)
    {
        var line = GetLine(lineInfo);
        string? catalogName = null;
        string? schemaName = null;
        string? tableName = null;
        string? tablespace = null;
        string? remarks = null;
        bool? ifNotExists = null;
        string? tableType = null;

        if (reader.HasAttributes)
        {
            while (reader.MoveToNextAttribute())
            {
                if (reader.NamespaceURI == XmlnsNamespace) continue;
                switch (reader.LocalName)
                {
                    case "tableName": tableName = Substitute(reader.Value, props); break;
                    case "catalogName": catalogName = Substitute(reader.Value, props); break;
                    case "schemaName": schemaName = Substitute(reader.Value, props); break;
                    case "tablespace": tablespace = Substitute(reader.Value, props); break;
                    case "remarks": remarks = Substitute(reader.Value, props); break;
                    case "ifNotExists": ifNotExists = ParseNullableBool(reader.Value, props); break;
                    case "tableType": tableType = Substitute(reader.Value, props); break;
                    default:
                        var n = reader.LocalName;
                        if (string.Equals(n, "tableName", StringComparison.OrdinalIgnoreCase)) tableName = Substitute(reader.Value, props);
                        else if (string.Equals(n, "catalogName", StringComparison.OrdinalIgnoreCase)) catalogName = Substitute(reader.Value, props);
                        else if (string.Equals(n, "schemaName", StringComparison.OrdinalIgnoreCase)) schemaName = Substitute(reader.Value, props);
                        else if (string.Equals(n, "tablespace", StringComparison.OrdinalIgnoreCase)) tablespace = Substitute(reader.Value, props);
                        else if (string.Equals(n, "remarks", StringComparison.OrdinalIgnoreCase)) remarks = Substitute(reader.Value, props);
                        else if (string.Equals(n, "ifNotExists", StringComparison.OrdinalIgnoreCase)) ifNotExists = ParseNullableBool(reader.Value, props);
                        else if (string.Equals(n, "tableType", StringComparison.OrdinalIgnoreCase)) tableType = Substitute(reader.Value, props);
                        break;
                }
            }

            reader.MoveToElement();
        }

        if (string.IsNullOrEmpty(tableName))
        {
            throw new ChangeLogParseException("Missing required property 'tableName' in 'createTable'.", filePath, line);
        }

        var columns = ReadChildColumns(reader, lineInfo, filePath, props);
        return new CreateTableChange
        {
            CatalogName = catalogName,
            SchemaName = schemaName,
            TableName = tableName,
            Tablespace = tablespace,
            Remarks = remarks,
            IfNotExists = ifNotExists,
            TableType = tableType,
            Columns = columns
        };
    }

    private static AddColumnChange ParseAddColumn(XmlReader reader, IXmlLineInfo? lineInfo, string filePath, PropertySubstitutor? props)
    {
        var line = GetLine(lineInfo);
        string? catalogName = null;
        string? schemaName = null;
        string? tableName = null;

        if (reader.HasAttributes)
        {
            while (reader.MoveToNextAttribute())
            {
                if (reader.NamespaceURI == XmlnsNamespace) continue;
                switch (reader.LocalName)
                {
                    case "tableName": tableName = Substitute(reader.Value, props); break;
                    case "catalogName": catalogName = Substitute(reader.Value, props); break;
                    case "schemaName": schemaName = Substitute(reader.Value, props); break;
                    default:
                        var n = reader.LocalName;
                        if (string.Equals(n, "tableName", StringComparison.OrdinalIgnoreCase)) tableName = Substitute(reader.Value, props);
                        else if (string.Equals(n, "catalogName", StringComparison.OrdinalIgnoreCase)) catalogName = Substitute(reader.Value, props);
                        else if (string.Equals(n, "schemaName", StringComparison.OrdinalIgnoreCase)) schemaName = Substitute(reader.Value, props);
                        break;
                }
            }

            reader.MoveToElement();
        }

        if (string.IsNullOrEmpty(tableName))
        {
            throw new ChangeLogParseException("Missing required property 'tableName' in 'addColumn'.", filePath, line);
        }

        return new AddColumnChange
        {
            CatalogName = catalogName,
            SchemaName = schemaName,
            TableName = tableName,
            Columns = ReadChildColumns(reader, lineInfo, filePath, props)
        };
    }

    private static CreateIndexChange ParseCreateIndex(XmlReader reader, IXmlLineInfo? lineInfo, string filePath, PropertySubstitutor? props)
    {
        var line = GetLine(lineInfo);
        string? catalogName = null;
        string? schemaName = null;
        string? tableName = null;
        string? indexName = null;
        string? tablespace = null;
        bool? unique = null;
        bool? clustered = null;
        string? associatedWith = null;

        if (reader.HasAttributes)
        {
            while (reader.MoveToNextAttribute())
            {
                if (reader.NamespaceURI == XmlnsNamespace) continue;
                switch (reader.LocalName)
                {
                    case "tableName": tableName = Substitute(reader.Value, props); break;
                    case "indexName": indexName = Substitute(reader.Value, props); break;
                    case "catalogName": catalogName = Substitute(reader.Value, props); break;
                    case "schemaName": schemaName = Substitute(reader.Value, props); break;
                    case "tablespace": tablespace = Substitute(reader.Value, props); break;
                    case "unique": unique = ParseNullableBool(reader.Value, props); break;
                    case "clustered": clustered = ParseNullableBool(reader.Value, props); break;
                    case "associatedWith": associatedWith = Substitute(reader.Value, props); break;
                    default:
                        var n = reader.LocalName;
                        if (string.Equals(n, "tableName", StringComparison.OrdinalIgnoreCase)) tableName = Substitute(reader.Value, props);
                        else if (string.Equals(n, "indexName", StringComparison.OrdinalIgnoreCase)) indexName = Substitute(reader.Value, props);
                        else if (string.Equals(n, "catalogName", StringComparison.OrdinalIgnoreCase)) catalogName = Substitute(reader.Value, props);
                        else if (string.Equals(n, "schemaName", StringComparison.OrdinalIgnoreCase)) schemaName = Substitute(reader.Value, props);
                        else if (string.Equals(n, "tablespace", StringComparison.OrdinalIgnoreCase)) tablespace = Substitute(reader.Value, props);
                        else if (string.Equals(n, "unique", StringComparison.OrdinalIgnoreCase)) unique = ParseNullableBool(reader.Value, props);
                        else if (string.Equals(n, "clustered", StringComparison.OrdinalIgnoreCase)) clustered = ParseNullableBool(reader.Value, props);
                        else if (string.Equals(n, "associatedWith", StringComparison.OrdinalIgnoreCase)) associatedWith = Substitute(reader.Value, props);
                        break;
                }
            }

            reader.MoveToElement();
        }

        if (string.IsNullOrEmpty(tableName))
        {
            throw new ChangeLogParseException("Missing required property 'tableName' in 'createIndex'.", filePath, line);
        }

        if (string.IsNullOrEmpty(indexName))
        {
            throw new ChangeLogParseException("Missing required property 'indexName' in 'createIndex'.", filePath, line);
        }

        return new CreateIndexChange
        {
            CatalogName = catalogName,
            SchemaName = schemaName,
            TableName = tableName,
            IndexName = indexName,
            Tablespace = tablespace,
            Unique = unique,
            Clustered = clustered,
            AssociatedWith = associatedWith,
            Columns = ReadChildColumns(reader, lineInfo, filePath, props)
        };
    }

    private static InsertChange ParseInsert(XmlReader reader, IXmlLineInfo? lineInfo, string filePath, PropertySubstitutor? props)
    {
        var line = GetLine(lineInfo);
        string? catalogName = null;
        string? schemaName = null;
        string? tableName = null;
        string? dbms = null;

        if (reader.HasAttributes)
        {
            while (reader.MoveToNextAttribute())
            {
                if (reader.NamespaceURI == XmlnsNamespace) continue;
                switch (reader.LocalName)
                {
                    case "tableName": tableName = Substitute(reader.Value, props); break;
                    case "catalogName": catalogName = Substitute(reader.Value, props); break;
                    case "schemaName": schemaName = Substitute(reader.Value, props); break;
                    case "dbms": dbms = Substitute(reader.Value, props); break;
                    default:
                        var n = reader.LocalName;
                        if (string.Equals(n, "tableName", StringComparison.OrdinalIgnoreCase)) tableName = Substitute(reader.Value, props);
                        else if (string.Equals(n, "catalogName", StringComparison.OrdinalIgnoreCase)) catalogName = Substitute(reader.Value, props);
                        else if (string.Equals(n, "schemaName", StringComparison.OrdinalIgnoreCase)) schemaName = Substitute(reader.Value, props);
                        else if (string.Equals(n, "dbms", StringComparison.OrdinalIgnoreCase)) dbms = Substitute(reader.Value, props);
                        break;
                }
            }

            reader.MoveToElement();
        }

        if (string.IsNullOrEmpty(tableName))
        {
            throw new ChangeLogParseException("Missing required property 'tableName' in 'insert'.", filePath, line);
        }

        return new InsertChange
        {
            CatalogName = catalogName,
            SchemaName = schemaName,
            TableName = tableName,
            Dbms = dbms,
            Columns = ReadChildColumns(reader, lineInfo, filePath, props)
        };
    }

    private static SqlChange ParseSql(XmlReader reader, StringBuilder textSb, PropertySubstitutor? props)
    {
        string? sqlAttr = null;
        string? dbms = null;
        var splitStatements = true;
        var stripComments = false;
        string? endDelimiter = null;
        string? comment = null;

        if (reader.HasAttributes)
        {
            while (reader.MoveToNextAttribute())
            {
                if (reader.NamespaceURI == XmlnsNamespace) continue;
                switch (reader.LocalName)
                {
                    case "sql": sqlAttr = Substitute(reader.Value, props); break;
                    case "dbms": dbms = Substitute(reader.Value, props); break;
                    case "splitStatements": splitStatements = ParseBool(reader.Value, props, true); break;
                    case "stripComments": stripComments = ParseBool(reader.Value, props, false); break;
                    case "endDelimiter": endDelimiter = Substitute(reader.Value, props); break;
                    case "comment": comment = Substitute(reader.Value, props); break;
                    default:
                        var n = reader.LocalName;
                        if (string.Equals(n, "sql", StringComparison.OrdinalIgnoreCase)) sqlAttr = Substitute(reader.Value, props);
                        else if (string.Equals(n, "dbms", StringComparison.OrdinalIgnoreCase)) dbms = Substitute(reader.Value, props);
                        else if (string.Equals(n, "splitStatements", StringComparison.OrdinalIgnoreCase)) splitStatements = ParseBool(reader.Value, props, true);
                        else if (string.Equals(n, "stripComments", StringComparison.OrdinalIgnoreCase)) stripComments = ParseBool(reader.Value, props, false);
                        else if (string.Equals(n, "endDelimiter", StringComparison.OrdinalIgnoreCase)) endDelimiter = Substitute(reader.Value, props);
                        else if (string.Equals(n, "comment", StringComparison.OrdinalIgnoreCase)) comment = Substitute(reader.Value, props);
                        break;
                }
            }

            reader.MoveToElement();
        }

        string? directText = null;
        if (!reader.IsEmptyElement)
        {
            textSb.Clear();
            var depth = reader.Depth;
            while (reader.Read())
            {
                switch (reader.NodeType)
                {
                    case XmlNodeType.Text:
                    case XmlNodeType.CDATA:
                    case XmlNodeType.SignificantWhitespace:
                        textSb.Append(reader.Value);
                        break;
                    case XmlNodeType.Element:
                        if (string.Equals(reader.LocalName, "comment", StringComparison.OrdinalIgnoreCase))
                        {
                            comment = ReadInnerTextDirect(reader, props);
                        }
                        else
                        {
                            reader.Skip();
                            if (reader.NodeType == XmlNodeType.EndElement && reader.Depth == depth)
                            {
                                goto done;
                            }
                        }

                        break;
                    case XmlNodeType.EndElement:
                        if (reader.Depth == depth)
                        {
                            goto done;
                        }

                        break;
                }
            }

        done:
            if (textSb.Length > 0)
            {
                var trimmed = TrimStringBuilder(textSb);
                if (trimmed.Length > 0)
                {
                    directText = Substitute(trimmed, props);
                }
            }
        }

        return new SqlChange
        {
            Sql = sqlAttr ?? directText ?? string.Empty,
            Dbms = dbms,
            SplitStatements = splitStatements,
            StripComments = stripComments,
            EndDelimiter = endDelimiter,
            Comment = comment
        };
    }

    private static List<ColumnConfig> ReadChildColumns(XmlReader reader, IXmlLineInfo? lineInfo, string filePath, PropertySubstitutor? props)
    {
        if (reader.IsEmptyElement)
        {
            return [];
        }

        var list = new List<ColumnConfig>(4);
        var depth = reader.Depth;
        while (reader.Read())
        {
            if (reader.NodeType == XmlNodeType.Element)
            {
                if (string.Equals(reader.LocalName, "column", StringComparison.OrdinalIgnoreCase))
                {
                    list.Add(ParseColumn(reader, lineInfo, filePath, props));
                }
                else
                {
                    SkipElement(reader);
                }
            }
            else if (reader.NodeType == XmlNodeType.EndElement && reader.Depth == depth)
            {
                break;
            }
        }

        return list;
    }

    private static ColumnConfig ParseColumn(XmlReader reader, IXmlLineInfo? lineInfo, string filePath, PropertySubstitutor? props)
    {
        var line = GetLine(lineInfo);
        string? name = null;
        string? type = null;
        string? value = null;
        string? valueNumeric = null;
        bool? valueBoolean = null;
        string? valueDate = null;
        string? valueComputed = null;
        string? valueSequenceNext = null;
        string? valueSequenceCurrent = null;
        string? valueBlobFile = null;
        string? valueClobFile = null;
        string? defaultValue = null;
        string? defaultValueNumeric = null;
        bool? defaultValueBoolean = null;
        string? defaultValueDate = null;
        string? defaultValueComputed = null;
        string? defaultValueSequenceNext = null;
        string? defaultValueConstraintName = null;
        bool? autoIncrement = null;
        long? startWith = null;
        long? incrementBy = null;
        string? generationType = null;
        bool? defaultOnNull = null;
        string? remarks = null;
        string? encoding = null;
        bool? computed = null;
        bool? descending = null;
        string? beforeColumn = null;
        string? afterColumn = null;
        int? position = null;

        if (reader.HasAttributes)
        {
            while (reader.MoveToNextAttribute())
            {
                if (reader.NamespaceURI == XmlnsNamespace) continue;
                switch (reader.LocalName)
                {
                    case "name": name = Substitute(reader.Value, props); break;
                    case "type": type = Substitute(reader.Value, props); break;
                    case "value": value = Substitute(reader.Value, props); break;
                    case "valueNumeric": valueNumeric = Substitute(reader.Value, props); break;
                    case "valueBoolean": valueBoolean = ParseNullableBool(reader.Value, props); break;
                    case "valueDate": valueDate = Substitute(reader.Value, props); break;
                    case "valueComputed": valueComputed = Substitute(reader.Value, props); break;
                    case "valueSequenceNext": valueSequenceNext = Substitute(reader.Value, props); break;
                    case "valueSequenceCurrent": valueSequenceCurrent = Substitute(reader.Value, props); break;
                    case "valueBlobFile": valueBlobFile = Substitute(reader.Value, props); break;
                    case "valueClobFile": valueClobFile = Substitute(reader.Value, props); break;
                    case "defaultValue": defaultValue = Substitute(reader.Value, props); break;
                    case "defaultValueNumeric": defaultValueNumeric = Substitute(reader.Value, props); break;
                    case "defaultValueBoolean": defaultValueBoolean = ParseNullableBool(reader.Value, props); break;
                    case "defaultValueDate": defaultValueDate = Substitute(reader.Value, props); break;
                    case "defaultValueComputed": defaultValueComputed = Substitute(reader.Value, props); break;
                    case "defaultValueSequenceNext": defaultValueSequenceNext = Substitute(reader.Value, props); break;
                    case "defaultValueConstraintName": defaultValueConstraintName = Substitute(reader.Value, props); break;
                    case "autoIncrement": autoIncrement = ParseNullableBool(reader.Value, props); break;
                    case "startWith": startWith = ParseNullableInt64(reader.Value, "startWith", lineInfo, props); break;
                    case "incrementBy": incrementBy = ParseNullableInt64(reader.Value, "incrementBy", lineInfo, props); break;
                    case "generationType": generationType = Substitute(reader.Value, props); break;
                    case "defaultOnNull": defaultOnNull = ParseNullableBool(reader.Value, props); break;
                    case "remarks": remarks = Substitute(reader.Value, props); break;
                    case "encoding": encoding = Substitute(reader.Value, props); break;
                    case "computed": computed = ParseNullableBool(reader.Value, props); break;
                    case "descending": descending = ParseNullableBool(reader.Value, props); break;
                    case "beforeColumn": beforeColumn = Substitute(reader.Value, props); break;
                    case "afterColumn": afterColumn = Substitute(reader.Value, props); break;
                    case "position":
                    {
                        var p = ParseNullableInt64(reader.Value, "position", lineInfo, props);
                        position = p.HasValue ? checked((int)p.Value) : null;
                        break;
                    }
                    default:
                        var n = reader.LocalName;
                        if (string.Equals(n, "name", StringComparison.OrdinalIgnoreCase)) name = Substitute(reader.Value, props);
                        else if (string.Equals(n, "type", StringComparison.OrdinalIgnoreCase)) type = Substitute(reader.Value, props);
                        else if (string.Equals(n, "value", StringComparison.OrdinalIgnoreCase)) value = Substitute(reader.Value, props);
                        else if (string.Equals(n, "valueNumeric", StringComparison.OrdinalIgnoreCase)) valueNumeric = Substitute(reader.Value, props);
                        else if (string.Equals(n, "valueBoolean", StringComparison.OrdinalIgnoreCase)) valueBoolean = ParseNullableBool(reader.Value, props);
                        else if (string.Equals(n, "defaultValue", StringComparison.OrdinalIgnoreCase)) defaultValue = Substitute(reader.Value, props);
                        else if (string.Equals(n, "defaultValueNumeric", StringComparison.OrdinalIgnoreCase)) defaultValueNumeric = Substitute(reader.Value, props);
                        else if (string.Equals(n, "defaultValueBoolean", StringComparison.OrdinalIgnoreCase)) defaultValueBoolean = ParseNullableBool(reader.Value, props);
                        else if (string.Equals(n, "autoIncrement", StringComparison.OrdinalIgnoreCase)) autoIncrement = ParseNullableBool(reader.Value, props);
                        else if (string.Equals(n, "remarks", StringComparison.OrdinalIgnoreCase)) remarks = Substitute(reader.Value, props);
                        break;
                }
            }

            reader.MoveToElement();
        }

        if (string.IsNullOrEmpty(name))
        {
            throw new ChangeLogParseException("Missing required property 'name' in 'column'.", filePath, line);
        }

        ConstraintsConfig? constraints = null;
        if (!reader.IsEmptyElement)
        {
            var depth = reader.Depth;
            while (reader.Read())
            {
                if (reader.NodeType == XmlNodeType.Element)
                {
                    if (string.Equals(reader.LocalName, "constraints", StringComparison.OrdinalIgnoreCase))
                    {
                        constraints = ParseConstraints(reader, props);
                    }
                    else
                    {
                        SkipElement(reader);
                    }
                }
                else if (reader.NodeType == XmlNodeType.EndElement && reader.Depth == depth)
                {
                    break;
                }
            }
        }

        return new ColumnConfig
        {
            Name = name,
            Type = type,
            Value = value,
            ValueNumeric = valueNumeric,
            ValueBoolean = valueBoolean,
            ValueDate = valueDate,
            ValueComputed = valueComputed,
            ValueSequenceNext = valueSequenceNext,
            ValueSequenceCurrent = valueSequenceCurrent,
            ValueBlobFile = valueBlobFile,
            ValueClobFile = valueClobFile,
            DefaultValue = defaultValue,
            DefaultValueNumeric = defaultValueNumeric,
            DefaultValueBoolean = defaultValueBoolean,
            DefaultValueDate = defaultValueDate,
            DefaultValueComputed = defaultValueComputed,
            DefaultValueSequenceNext = defaultValueSequenceNext,
            DefaultValueConstraintName = defaultValueConstraintName,
            AutoIncrement = autoIncrement,
            StartWith = startWith,
            IncrementBy = incrementBy,
            GenerationType = generationType,
            DefaultOnNull = defaultOnNull,
            Remarks = remarks,
            Encoding = encoding,
            Computed = computed,
            Descending = descending,
            Constraints = constraints,
            BeforeColumn = beforeColumn,
            AfterColumn = afterColumn,
            Position = position
        };
    }

    private static ConstraintsConfig ParseConstraints(XmlReader reader, PropertySubstitutor? props)
    {
        bool? nullable = null;
        string? notNullConstraintName = null;
        bool? primaryKey = null;
        string? primaryKeyName = null;
        string? primaryKeyTablespace = null;
        bool? unique = null;
        string? uniqueConstraintName = null;
        string? references = null;
        string? referencedTableCatalogName = null;
        string? referencedTableSchemaName = null;
        string? referencedTableName = null;
        string? referencedColumnNames = null;
        string? foreignKeyName = null;
        bool? deleteCascade = null;
        bool? deferrable = null;
        bool? initiallyDeferred = null;
        string? checkConstraint = null;
        bool? validateNullable = null;
        bool? validateUnique = null;
        bool? validatePrimaryKey = null;
        bool? validateForeignKey = null;

        if (reader.HasAttributes)
        {
            while (reader.MoveToNextAttribute())
            {
                if (reader.NamespaceURI == XmlnsNamespace) continue;
                switch (reader.LocalName)
                {
                    case "nullable": nullable = ParseNullableBool(reader.Value, props); break;
                    case "primaryKey": primaryKey = ParseNullableBool(reader.Value, props); break;
                    case "unique": unique = ParseNullableBool(reader.Value, props); break;
                    case "notNullConstraintName": notNullConstraintName = Substitute(reader.Value, props); break;
                    case "primaryKeyName": primaryKeyName = Substitute(reader.Value, props); break;
                    case "primaryKeyTablespace": primaryKeyTablespace = Substitute(reader.Value, props); break;
                    case "uniqueConstraintName": uniqueConstraintName = Substitute(reader.Value, props); break;
                    case "references": references = Substitute(reader.Value, props); break;
                    case "referencedTableCatalogName": referencedTableCatalogName = Substitute(reader.Value, props); break;
                    case "referencedTableSchemaName": referencedTableSchemaName = Substitute(reader.Value, props); break;
                    case "referencedTableName": referencedTableName = Substitute(reader.Value, props); break;
                    case "referencedColumnNames": referencedColumnNames = Substitute(reader.Value, props); break;
                    case "foreignKeyName": foreignKeyName = Substitute(reader.Value, props); break;
                    case "deleteCascade": deleteCascade = ParseNullableBool(reader.Value, props); break;
                    case "deferrable": deferrable = ParseNullableBool(reader.Value, props); break;
                    case "initiallyDeferred": initiallyDeferred = ParseNullableBool(reader.Value, props); break;
                    case "checkConstraint": checkConstraint = Substitute(reader.Value, props); break;
                    case "validateNullable": validateNullable = ParseNullableBool(reader.Value, props); break;
                    case "validateUnique": validateUnique = ParseNullableBool(reader.Value, props); break;
                    case "validatePrimaryKey": validatePrimaryKey = ParseNullableBool(reader.Value, props); break;
                    case "validateForeignKey": validateForeignKey = ParseNullableBool(reader.Value, props); break;
                    default:
                        var n = reader.LocalName;
                        if (string.Equals(n, "nullable", StringComparison.OrdinalIgnoreCase)) nullable = ParseNullableBool(reader.Value, props);
                        else if (string.Equals(n, "primaryKey", StringComparison.OrdinalIgnoreCase)) primaryKey = ParseNullableBool(reader.Value, props);
                        else if (string.Equals(n, "unique", StringComparison.OrdinalIgnoreCase)) unique = ParseNullableBool(reader.Value, props);
                        else if (string.Equals(n, "foreignKeyName", StringComparison.OrdinalIgnoreCase)) foreignKeyName = Substitute(reader.Value, props);
                        else if (string.Equals(n, "references", StringComparison.OrdinalIgnoreCase)) references = Substitute(reader.Value, props);
                        break;
                }
            }

            reader.MoveToElement();
        }

        if (!reader.IsEmptyElement)
        {
            SkipElement(reader);
        }

        return new ConstraintsConfig
        {
            Nullable = nullable,
            NotNullConstraintName = notNullConstraintName,
            PrimaryKey = primaryKey,
            PrimaryKeyName = primaryKeyName,
            PrimaryKeyTablespace = primaryKeyTablespace,
            Unique = unique,
            UniqueConstraintName = uniqueConstraintName,
            References = references,
            ReferencedTableCatalogName = referencedTableCatalogName,
            ReferencedTableSchemaName = referencedTableSchemaName,
            ReferencedTableName = referencedTableName,
            ReferencedColumnNames = referencedColumnNames,
            ForeignKeyName = foreignKeyName,
            DeleteCascade = deleteCascade,
            Deferrable = deferrable,
            InitiallyDeferred = initiallyDeferred,
            CheckConstraint = checkConstraint,
            ValidateNullable = validateNullable,
            ValidateUnique = validateUnique,
            ValidatePrimaryKey = validatePrimaryKey,
            ValidateForeignKey = validateForeignKey
        };
    }

    private static PreconditionSet ParsePreconditionSet(XmlReader reader, IXmlLineInfo? lineInfo, string filePath, PropertySubstitutor? props)
    {
        var onFail = PreconditionOnFail.Halt;
        var onError = PreconditionOnError.Halt;
        var onSqlOutput = PreconditionOnSqlOutput.Ignore;
        string? onFailMessage = null;
        string? onErrorMessage = null;

        if (reader.HasAttributes)
        {
            while (reader.MoveToNextAttribute())
            {
                if (reader.NamespaceURI == XmlnsNamespace) continue;
                switch (reader.LocalName)
                {
                    case "onFail": onFail = PreconditionActionParser.ParseOnFail(Substitute(reader.Value, props)); break;
                    case "onError": onError = PreconditionActionParser.ParseOnError(Substitute(reader.Value, props)); break;
                    case "onSqlOutput": onSqlOutput = PreconditionActionParser.ParseOnSqlOutput(Substitute(reader.Value, props)); break;
                    case "onFailMessage": onFailMessage = Substitute(reader.Value, props); break;
                    case "onErrorMessage": onErrorMessage = Substitute(reader.Value, props); break;
                }
            }

            reader.MoveToElement();
        }

        var items = new List<PreconditionBase>();
        if (!reader.IsEmptyElement)
        {
            var depth = reader.Depth;
            while (reader.Read())
            {
                if (reader.NodeType == XmlNodeType.Element)
                {
                    items.Add(ParsePrecondition(reader, lineInfo, filePath, props));
                }
                else if (reader.NodeType == XmlNodeType.EndElement && reader.Depth == depth)
                {
                    break;
                }
            }
        }

        return new PreconditionSet
        {
            OnFail = onFail,
            OnError = onError,
            OnSqlOutput = onSqlOutput,
            OnFailMessage = onFailMessage,
            OnErrorMessage = onErrorMessage,
            Preconditions = items
        };
    }

    private static PreconditionBase ParsePrecondition(XmlReader reader, IXmlLineInfo? lineInfo, string filePath, PropertySubstitutor? props)
    {
        var name = reader.LocalName;
        if (string.Equals(name, "and", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(name, "or", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(name, "not", StringComparison.OrdinalIgnoreCase))
        {
            var children = new List<PreconditionBase>();
            if (!reader.IsEmptyElement)
            {
                var depth = reader.Depth;
                while (reader.Read())
                {
                    if (reader.NodeType == XmlNodeType.Element)
                    {
                        children.Add(ParsePrecondition(reader, lineInfo, filePath, props));
                    }
                    else if (reader.NodeType == XmlNodeType.EndElement && reader.Depth == depth)
                    {
                        break;
                    }
                }
            }

            if (string.Equals(name, "and", StringComparison.OrdinalIgnoreCase))
                return new AndPrecondition { Preconditions = children };
            if (string.Equals(name, "or", StringComparison.OrdinalIgnoreCase))
                return new OrPrecondition { Preconditions = children };
            return new NotPrecondition { Preconditions = children };
        }

        return PreconditionModelCodec.ParseOne(name, ReadElementAsStructured(reader, lineInfo), filePath, props);
    }

    private static RollbackDefinition ParseRollback(XmlReader reader, IXmlLineInfo? lineInfo, string filePath, PropertySubstitutor? props, StringBuilder textSb)
    {
        string? csId = null;
        string? csAuthor = null;
        string? csPath = null;
        var splitStatements = true;
        var stripComments = true;
        string? endDelimiter = null;

        if (reader.HasAttributes)
        {
            while (reader.MoveToNextAttribute())
            {
                if (reader.NamespaceURI == XmlnsNamespace) continue;
                switch (reader.LocalName)
                {
                    case "changeSetId": csId = Substitute(reader.Value, props); break;
                    case "changeSetAuthor": csAuthor = Substitute(reader.Value, props); break;
                    case "changeSetPath": csPath = Substitute(reader.Value, props); break;
                    case "splitStatements": splitStatements = ParseBool(reader.Value, props, true); break;
                    case "stripComments": stripComments = ParseBool(reader.Value, props, true); break;
                    case "endDelimiter": endDelimiter = Substitute(reader.Value, props); break;
                }
            }

            reader.MoveToElement();
        }

        if (!string.IsNullOrEmpty(csId))
        {
            if (!reader.IsEmptyElement)
            {
                SkipElement(reader);
            }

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

        List<ChangeBase>? changes = null;
        textSb.Clear();

        if (!reader.IsEmptyElement)
        {
            var depth = reader.Depth;
            while (reader.Read())
            {
                switch (reader.NodeType)
                {
                    case XmlNodeType.Element:
                        (changes ??= []).Add(ParseChangeElement(reader, reader.LocalName, lineInfo, filePath, props, textSb));
                        break;
                    case XmlNodeType.Text:
                    case XmlNodeType.CDATA:
                    case XmlNodeType.SignificantWhitespace:
                        textSb.Append(reader.Value);
                        break;
                    case XmlNodeType.EndElement:
                        if (reader.Depth == depth)
                        {
                            goto done;
                        }

                        break;
                }
            }
        }

    done:
        string? trimmed = null;
        if (textSb.Length > 0)
        {
            var t = TrimStringBuilder(textSb);
            if (t.Length > 0)
            {
                trimmed = Substitute(t, props);
            }
        }

        if (changes is null && trimmed is null)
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
            Changes = changes ?? (IReadOnlyList<ChangeBase>)[],
            RawSql = trimmed,
            SplitStatements = splitStatements,
            StripComments = stripComments,
            EndDelimiter = endDelimiter
        };
    }

    private static void ParseModifySqlInto(XmlReader reader, IXmlLineInfo? lineInfo, PropertySubstitutor? props, List<ModifySqlRule> rules)
    {
        string? dbms = null;
        string? contextFilter = null;
        string? context = null;
        string? labels = null;
        var applyToRollback = false;

        if (reader.HasAttributes)
        {
            while (reader.MoveToNextAttribute())
            {
                if (reader.NamespaceURI == XmlnsNamespace) continue;
                switch (reader.LocalName)
                {
                    case "dbms": dbms = Substitute(reader.Value, props); break;
                    case "contextFilter": contextFilter = Substitute(reader.Value, props); break;
                    case "context": context = Substitute(reader.Value, props); break;
                    case "labels": labels = Substitute(reader.Value, props); break;
                    case "applyToRollback": applyToRollback = ParseBool(reader.Value, props, false); break;
                }
            }

            reader.MoveToElement();
        }

        var parentContext = contextFilter ?? context;
        if (reader.IsEmptyElement)
        {
            return;
        }

        var depth = reader.Depth;
        while (reader.Read())
        {
            if (reader.NodeType == XmlNodeType.Element)
            {
                var mode = ChangeModelMapper.ParseModifySqlMode(reader.LocalName);
                string? val = null;
                string? replace = null;
                string? with = null;
                string? childDbms = null;
                string? childContextFilter = null;
                string? childContext = null;
                string? childLabels = null;
                var childApplyToRollback = applyToRollback;

                if (reader.HasAttributes)
                {
                    while (reader.MoveToNextAttribute())
                    {
                        if (reader.NamespaceURI == XmlnsNamespace) continue;
                        switch (reader.LocalName)
                        {
                            case "value": val = Substitute(reader.Value, props); break;
                            case "replace": replace = Substitute(reader.Value, props); break;
                            case "with": with = Substitute(reader.Value, props); break;
                            case "dbms": childDbms = Substitute(reader.Value, props); break;
                            case "contextFilter": childContextFilter = Substitute(reader.Value, props); break;
                            case "context": childContext = Substitute(reader.Value, props); break;
                            case "labels": childLabels = Substitute(reader.Value, props); break;
                            case "applyToRollback": childApplyToRollback = ParseBool(reader.Value, props, applyToRollback); break;
                        }
                    }

                    reader.MoveToElement();
                }

                if (!reader.IsEmptyElement)
                {
                    SkipElement(reader);
                }

                rules.Add(new ModifySqlRule
                {
                    Mode = mode,
                    Value = val,
                    Replace = replace,
                    With = with,
                    Dbms = childDbms ?? dbms,
                    Context = childContextFilter ?? childContext ?? parentContext,
                    Labels = childLabels ?? labels,
                    ApplyToRollback = childApplyToRollback
                });
            }
            else if (reader.NodeType == XmlNodeType.EndElement && reader.Depth == depth)
            {
                break;
            }
        }
    }

    private static StructuredNode ReadElementAsStructured(XmlReader reader, IXmlLineInfo? lineInfo)
    {
        var line = GetLine(lineInfo) ?? 0;
        var props = new List<KeyValuePair<string, StructuredNode>>();

        if (reader.HasAttributes)
        {
            while (reader.MoveToNextAttribute())
            {
                if (reader.NamespaceURI == XmlnsNamespace) continue;
                props.Add(new KeyValuePair<string, StructuredNode>(reader.LocalName, StructuredNode.Scalar(reader.Value, line)));
            }

            reader.MoveToElement();
        }

        if (reader.IsEmptyElement)
        {
            return StructuredNode.Object(props, line);
        }

        List<StructuredNode>? columns = null;
        List<StructuredNode>? paramsList = null;
        List<StructuredNode>? argsList = null;
        List<StructuredNode>? whereParams = null;
        Dictionary<string, List<StructuredNode>>? childGroups = null;
        StringBuilder? textSb = null;

        var depth = reader.Depth;
        while (reader.Read())
        {
            switch (reader.NodeType)
            {
                case XmlNodeType.Element:
                {
                    var localName = reader.LocalName;
                    var childLine = GetLine(lineInfo) ?? 0;
                    if (string.Equals(localName, "column", StringComparison.OrdinalIgnoreCase))
                    {
                        (columns ??= []).Add(StructuredNode.Object([new KeyValuePair<string, StructuredNode>("column", ReadElementAsStructured(reader, lineInfo))], childLine));
                    }
                    else if (string.Equals(localName, "param", StringComparison.OrdinalIgnoreCase))
                    {
                        (paramsList ??= []).Add(StructuredNode.Object([new KeyValuePair<string, StructuredNode>("param", ReadElementAsStructured(reader, lineInfo))], childLine));
                    }
                    else if (string.Equals(localName, "arg", StringComparison.OrdinalIgnoreCase))
                    {
                        (argsList ??= []).Add(StructuredNode.Object([new KeyValuePair<string, StructuredNode>("arg", ReadElementAsStructured(reader, lineInfo))], childLine));
                    }
                    else if (string.Equals(localName, "whereParams", StringComparison.OrdinalIgnoreCase))
                    {
                        if (!reader.IsEmptyElement)
                        {
                            var wpDepth = reader.Depth;
                            while (reader.Read())
                            {
                                if (reader.NodeType == XmlNodeType.Element)
                                {
                                    var wpLine = GetLine(lineInfo) ?? 0;
                                    (whereParams ??= []).Add(StructuredNode.Object([new KeyValuePair<string, StructuredNode>("param", ReadElementAsStructured(reader, lineInfo))], wpLine));
                                }
                                else if (reader.NodeType == XmlNodeType.EndElement && reader.Depth == wpDepth)
                                {
                                    break;
                                }
                            }
                        }
                    }
                    else if (string.Equals(localName, "where", StringComparison.OrdinalIgnoreCase))
                    {
                        props.Add(new KeyValuePair<string, StructuredNode>("where", StructuredNode.Scalar(ReadInnerTextRaw(reader), childLine)));
                    }
                    else if (string.Equals(localName, "comment", StringComparison.OrdinalIgnoreCase))
                    {
                        props.Add(new KeyValuePair<string, StructuredNode>("comment", StructuredNode.Scalar(ReadInnerTextRaw(reader), childLine)));
                    }
                    else if (string.Equals(localName, "constraints", StringComparison.OrdinalIgnoreCase))
                    {
                        props.Add(new KeyValuePair<string, StructuredNode>("constraints", ReadElementAsStructured(reader, lineInfo)));
                    }
                    else
                    {
                        childGroups ??= new Dictionary<string, List<StructuredNode>>(StringComparer.OrdinalIgnoreCase);
                        if (!childGroups.TryGetValue(localName, out var list))
                        {
                            list = [];
                            childGroups[localName] = list;
                        }

                        list.Add(ReadElementAsStructured(reader, lineInfo));
                    }

                    break;
                }
                case XmlNodeType.Text:
                case XmlNodeType.CDATA:
                case XmlNodeType.SignificantWhitespace:
                    (textSb ??= new StringBuilder()).Append(reader.Value);
                    break;
                case XmlNodeType.EndElement:
                    if (reader.Depth == depth)
                    {
                        goto done;
                    }

                    break;
            }
        }

    done:
        if (columns is not null) props.Add(new KeyValuePair<string, StructuredNode>("columns", StructuredNode.Array(columns, line)));
        if (paramsList is not null) props.Add(new KeyValuePair<string, StructuredNode>("params", StructuredNode.Array(paramsList, line)));
        if (argsList is not null) props.Add(new KeyValuePair<string, StructuredNode>("args", StructuredNode.Array(argsList, line)));
        if (whereParams is not null) props.Add(new KeyValuePair<string, StructuredNode>("whereParams", StructuredNode.Array(whereParams, line)));

        if (childGroups is not null)
        {
            foreach (var kvp in childGroups)
            {
                props.Add(kvp.Value.Count == 1
                    ? new KeyValuePair<string, StructuredNode>(kvp.Key, kvp.Value[0])
                    : new KeyValuePair<string, StructuredNode>(kvp.Key, StructuredNode.Array(kvp.Value, line)));
            }
        }

        if (textSb is not null && textSb.Length > 0)
        {
            var trimmed = TrimStringBuilder(textSb);
            if (trimmed.Length > 0)
            {
                props.Add(new KeyValuePair<string, StructuredNode>("text", StructuredNode.Scalar(trimmed, line)));
            }
        }

        return StructuredNode.Object(props, line);
    }

    private static string? ReadElementText(XmlReader reader, StringBuilder textSb, PropertySubstitutor? props)
    {
        if (reader.IsEmptyElement)
        {
            return Substitute(string.Empty, props);
        }

        textSb.Clear();
        var depth = reader.Depth;
        while (reader.Read())
        {
            if (reader.NodeType is XmlNodeType.Text or XmlNodeType.CDATA or XmlNodeType.SignificantWhitespace)
            {
                textSb.Append(reader.Value);
            }
            else if (reader.NodeType == XmlNodeType.EndElement && reader.Depth == depth)
            {
                break;
            }
        }

        var trimmed = TrimStringBuilder(textSb);
        return Substitute(trimmed, props);
    }

    private static string? ReadInnerTextDirect(XmlReader reader, PropertySubstitutor? props)
    {
        if (reader.IsEmptyElement)
        {
            return Substitute(string.Empty, props);
        }

        return Substitute(ReadInnerTextRaw(reader), props);
    }

    private static string ReadInnerTextRaw(XmlReader reader)
    {
        if (reader.IsEmptyElement)
        {
            return string.Empty;
        }

        StringBuilder? sb = null;
        string? first = null;
        var depth = reader.Depth;
        while (reader.Read())
        {
            if (reader.NodeType is XmlNodeType.Text or XmlNodeType.CDATA or XmlNodeType.SignificantWhitespace or XmlNodeType.Whitespace)
            {
                if (first is null && sb is null)
                {
                    first = reader.Value;
                }
                else
                {
                    sb ??= new StringBuilder(first);
                    sb.Append(reader.Value);
                }
            }
            else if (reader.NodeType == XmlNodeType.EndElement && reader.Depth == depth)
            {
                break;
            }
        }

        return sb is not null ? sb.ToString() : (first ?? string.Empty);
    }

    private static void SkipElement(XmlReader reader)
    {
        if (reader.IsEmptyElement)
        {
            return;
        }

        var depth = reader.Depth;
        while (reader.Read())
        {
            if (reader.NodeType == XmlNodeType.EndElement && reader.Depth == depth)
            {
                break;
            }
        }
    }

    private static string TrimStringBuilder(StringBuilder sb)
    {
        var start = 0;
        var len = sb.Length;
        while (start < len && char.IsWhiteSpace(sb[start]))
        {
            start++;
        }

        var end = len - 1;
        while (end >= start && char.IsWhiteSpace(sb[end]))
        {
            end--;
        }

        return end < start ? string.Empty : sb.ToString(start, end - start + 1);
    }

    private static bool ParseBool(string value, PropertySubstitutor? props, bool defaultValue) =>
        ParseNullableBool(value, props) ?? defaultValue;

    private static bool? ParseNullableBool(string value, PropertySubstitutor? props)
    {
        var sub = props is not null ? props.Substitute(value) : value;
        return StructuredNode.ParseBoolString(sub);
    }

    private static long? ParseNullableInt64(string value, string name, IXmlLineInfo? lineInfo, PropertySubstitutor? props)
    {
        var sub = props is not null ? props.Substitute(value) : value;
        if (string.IsNullOrWhiteSpace(sub))
        {
            return null;
        }

        if (long.TryParse(sub, NumberStyles.Integer, CultureInfo.InvariantCulture, out var result))
        {
            return result;
        }

        throw new ChangeLogParseException($"Invalid integer value '{sub}' for property '{name}'.", lineNumber: GetLine(lineInfo) ?? 0);
    }

    private static OnValidationFail ParseOnValidationFail(string value, PropertySubstitutor? props) =>
        props is not null
            ? ChangeModelMapper.ParseOnValidationFail(props.Substitute(value))
            : ChangeModelMapper.ParseOnValidationFailSpan(value.AsSpan());

    private static RunOrder ParseRunOrder(string value, PropertySubstitutor? props) =>
        props is not null
            ? ChangeModelMapper.ParseRunOrder(props.Substitute(value))
            : ChangeModelMapper.ParseRunOrderSpan(value.AsSpan());

    private static string? Substitute(string? value, PropertySubstitutor? props) =>
        props is not null ? props.Substitute(value) : value;

    private static int? GetLine(IXmlLineInfo? info) =>
        info is not null && info.HasLineInfo() ? info.LineNumber : null;
}
