using System.Globalization;
using System.Runtime.CompilerServices;
using DotSchema.Core.Abstractions;
using DotSchema.Core.Changes;
using DotSchema.Core.Exceptions;
using DotSchema.Core.Expressions;
using DotSchema.Core.Model;
using DotSchema.Parsers.Common;

namespace DotSchema.Parsers.Yaml;

public sealed class YamlChangeLogParser : IChangeLogParser
{
    private static readonly string[] Extensions = [".yaml", ".yml"];

    public IReadOnlyList<string> SupportedExtensions => Extensions;

    public bool CanParse(string filePath)
    {
        var ext = Path.GetExtension(filePath);
        return string.Equals(ext, ".yaml", StringComparison.OrdinalIgnoreCase)
            || string.Equals(ext, ".yml", StringComparison.OrdinalIgnoreCase);
    }

    public DatabaseChangeLog Parse(string filePath, string content, PropertySubstitutor? properties = null)
    {
        var text = content ?? string.Empty;
        if (TryParseFast(filePath, text, properties, out var fastResult))
        {
            return fastResult;
        }

        var root = AotYamlParser.Parse(text, filePath);
        return ChangeModelMapper.ParseChangeLog(root, filePath, properties);
    }

    /// <summary>
    /// Single-pass zero-copy streaming YAML parser directly into DatabaseChangeLog models.
    /// Returns false (falling back cleanly to AotYamlParser + ChangeModelMapper) when encountering
    /// anchors, aliases, merge keys, flow collections, block scalars, directives, or rare elements.
    /// </summary>
    private static bool TryParseFast(
        string filePath,
        string content,
        PropertySubstitutor? props,
        out DatabaseChangeLog result)
    {
        result = null!;
        var reader = new FastYamlScanner(content);

        if (!reader.MoveNextContentLine(out var rootIndent, out var rootContent))
        {
            return false;
        }

        // Document marker "---" or directive "%" -> fallback
        if (rootContent[0] is '%' or '-' or '&' or '*' or '[' or '{')
        {
            return false;
        }

        if (!TrySplitSimpleEntry(rootContent, out var rootKey, out var rootVal))
        {
            return false;
        }

        if (!rootKey.Equals("databaseChangeLog", StringComparison.Ordinal) || !rootVal.IsEmpty)
        {
            return false;
        }

        var changeSets = new List<ChangeSet>(Math.Clamp(content.Length / 380, 4, 500_000));
        string? docLogicalFilePath = null;
        var hasItemIndent = false;
        var itemIndent = 0;

        while (reader.MoveNextContentLine(out var indent, out var lineContent))
        {
            if (lineContent.StartsWith("...", StringComparison.Ordinal) &&
                (lineContent.Length == 3 || char.IsWhiteSpace(lineContent[3])))
            {
                break;
            }

            if (indent <= rootIndent)
            {
                // Additional top-level YAML keys or unexpected structure
                return false;
            }

            if (!hasItemIndent)
            {
                hasItemIndent = true;
                itemIndent = indent;
            }
            else if (indent != itemIndent)
            {
                return false;
            }

            if (!TryConsumeSequenceDash(lineContent, out var afterDash, out var dashConsumed))
            {
                return false;
            }

            if (!TrySplitSimpleEntry(afterDash, out var entryKey, out var entryVal))
            {
                return false;
            }

            if (!entryKey.Equals("changeSet", StringComparison.Ordinal) || !entryVal.IsEmpty)
            {
                return false;
            }

            var csIndent = itemIndent + dashConsumed;
            if (!TryParseChangeSet(ref reader, csIndent, filePath, docLogicalFilePath, props, out var cs))
            {
                return false;
            }

            changeSets.Add(cs);
        }

        if (changeSets.Count == 0 && !hasItemIndent)
        {
            return false;
        }

        result = new DatabaseChangeLog
        {
            FilePath = filePath,
            PhysicalFilePath = filePath,
            LogicalFilePath = docLogicalFilePath,
            Properties = [],
            ChangeSets = changeSets,
            Includes = [],
            IncludeAlls = [],
            ModifySqlRules = []
        };
        return true;
    }

    private static bool TryParseChangeSet(
        ref FastYamlScanner reader,
        int minIndent,
        string filePath,
        string? docLogicalFilePath,
        PropertySubstitutor? props,
        out ChangeSet changeSet)
    {
        changeSet = null!;
        string? id = null;
        string? author = null;
        string? logicalFilePath = null;
        string? contextFilter = null;
        string? context = null;
        string? labels = null;
        string? dbms = null;
        string? comment = null;
        var runAlways = false;
        var runOnChange = false;
        var failOnError = true;
        var runInTransaction = true;
        var ignore = false;
        var onValidationFail = OnValidationFail.Halt;
        var runOrder = RunOrder.Default;
        string? oqsText = null;
        string? created = null;
        string? runWith = null;
        IReadOnlyList<ChangeBase> changes = [];

        var hasPropIndent = false;
        var propIndent = 0;

        while (reader.PeekNextContentLine(out var indent, out var lineContent))
        {
            if (indent < minIndent)
            {
                break;
            }

            if (!hasPropIndent)
            {
                hasPropIndent = true;
                propIndent = indent;
            }
            else if (indent != propIndent)
            {
                return false;
            }

            if (IsSequenceDash(lineContent))
            {
                break;
            }

            reader.ConsumePeeked();
            if (!TrySplitSimpleEntry(lineContent, out var key, out var val))
            {
                return false;
            }

            if (key.Length == 0)
            {
                return false;
            }

            switch (key[0])
            {
                case 'i':
                    if (key.Equals("id", StringComparison.Ordinal))
                    {
                        if (!TryReadSimpleScalar(val, props, out id)) return false;
                    }
                    else if (key.Equals("ignore", StringComparison.Ordinal))
                    {
                        if (!TryReadBool(val, props, out var b)) return false;
                        ignore = b ?? false;
                    }
                    else
                    {
                        return false;
                    }

                    break;
                case 'a':
                    if (key.Equals("author", StringComparison.Ordinal))
                    {
                        if (!TryReadSimpleScalar(val, props, out author)) return false;
                    }
                    else
                    {
                        return false;
                    }

                    break;
                case 'c':
                    if (key.Equals("changes", StringComparison.Ordinal))
                    {
                        if (!val.IsEmpty) return false;
                        if (!TryParseChanges(ref reader, propIndent + 1, filePath, props, out changes)) return false;
                    }
                    else if (key.Equals("contextFilter", StringComparison.Ordinal))
                    {
                        if (!TryReadSimpleScalar(val, props, out contextFilter)) return false;
                    }
                    else if (key.Equals("context", StringComparison.Ordinal))
                    {
                        if (!TryReadSimpleScalar(val, props, out context)) return false;
                    }
                    else if (key.Equals("comment", StringComparison.Ordinal))
                    {
                        if (!TryReadSimpleScalar(val, props, out comment)) return false;
                    }
                    else if (key.Equals("created", StringComparison.Ordinal))
                    {
                        if (!TryReadSimpleScalar(val, props, out created)) return false;
                    }
                    else
                    {
                        return false;
                    }

                    break;
                case 'l':
                    if (key.Equals("labels", StringComparison.Ordinal))
                    {
                        if (!TryReadSimpleScalar(val, props, out labels)) return false;
                    }
                    else if (key.Equals("logicalFilePath", StringComparison.Ordinal))
                    {
                        if (!TryReadSimpleScalar(val, props, out logicalFilePath)) return false;
                    }
                    else
                    {
                        return false;
                    }

                    break;
                case 'd':
                    if (key.Equals("dbms", StringComparison.Ordinal))
                    {
                        if (!TryReadSimpleScalar(val, props, out dbms)) return false;
                    }
                    else
                    {
                        return false;
                    }

                    break;
                case 'r':
                    if (key.Equals("runAlways", StringComparison.Ordinal))
                    {
                        if (!TryReadBool(val, props, out var b)) return false;
                        runAlways = b ?? false;
                    }
                    else if (key.Equals("runOnChange", StringComparison.Ordinal))
                    {
                        if (!TryReadBool(val, props, out var b)) return false;
                        runOnChange = b ?? false;
                    }
                    else if (key.Equals("runInTransaction", StringComparison.Ordinal))
                    {
                        if (!TryReadBool(val, props, out var b)) return false;
                        runInTransaction = b ?? true;
                    }
                    else if (key.Equals("runOrder", StringComparison.Ordinal))
                    {
                        if (!TryReadSimpleScalar(val, props, out var s)) return false;
                        runOrder = ChangeModelMapper.ParseRunOrder(s);
                    }
                    else if (key.Equals("runWith", StringComparison.Ordinal))
                    {
                        if (!TryReadSimpleScalar(val, props, out runWith)) return false;
                    }
                    else
                    {
                        return false;
                    }

                    break;
                case 'f':
                    if (key.Equals("failOnError", StringComparison.Ordinal))
                    {
                        if (!TryReadBool(val, props, out var b)) return false;
                        failOnError = b ?? true;
                    }
                    else
                    {
                        return false;
                    }

                    break;
                case 'o':
                    if (key.Equals("onValidationFail", StringComparison.Ordinal))
                    {
                        if (!TryReadSimpleScalar(val, props, out var s)) return false;
                        onValidationFail = ChangeModelMapper.ParseOnValidationFail(s);
                    }
                    else if (key.Equals("objectQuotingStrategy", StringComparison.Ordinal))
                    {
                        if (!TryReadSimpleScalar(val, props, out oqsText)) return false;
                    }
                    else
                    {
                        return false;
                    }

                    break;
                default:
                    // validCheckSum, preConditions, rollback, modifySql, unknown -> fallback cleanly
                    return false;
            }
        }

        if (string.IsNullOrEmpty(id) || string.IsNullOrEmpty(author))
        {
            return false;
        }

        ObjectQuotingStrategy? oqs = string.IsNullOrWhiteSpace(oqsText)
            ? null
            : ExecTypeExtensions.ParseObjectQuotingStrategy(oqsText);

        changeSet = new ChangeSet
        {
            Id = id,
            Author = author,
            FilePath = filePath,
            PhysicalFilePath = filePath,
            LogicalFilePath = logicalFilePath ?? docLogicalFilePath,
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
            ValidCheckSums = [],
            Changes = changes,
            Rollbacks = [],
            ModifySqlRules = []
        };
        return true;
    }

    private static bool TryParseChanges(
        ref FastYamlScanner reader,
        int minIndent,
        string filePath,
        PropertySubstitutor? props,
        out IReadOnlyList<ChangeBase> changes)
    {
        changes = [];
        ChangeBase? single = null;
        List<ChangeBase>? list = null;
        var hasItemIndent = false;
        var itemIndent = 0;

        while (reader.PeekNextContentLine(out var indent, out var lineContent))
        {
            if (indent < minIndent)
            {
                break;
            }

            if (!hasItemIndent)
            {
                hasItemIndent = true;
                itemIndent = indent;
            }
            else if (indent != itemIndent)
            {
                return false;
            }

            if (!IsSequenceDash(lineContent))
            {
                return false;
            }

            reader.ConsumePeeked();
            if (!TryConsumeSequenceDash(lineContent, out var afterDash, out var dashConsumed))
            {
                return false;
            }

            if (!TrySplitSimpleEntry(afterDash, out var changeKey, out var changeVal))
            {
                return false;
            }

            var bodyMinIndent = itemIndent + dashConsumed;
            ChangeBase change;
            if (changeKey.Equals("createTable", StringComparison.Ordinal) && changeVal.IsEmpty)
            {
                if (!TryParseCreateTable(ref reader, bodyMinIndent, props, out var ct)) return false;
                change = ct;
            }
            else if (changeKey.Equals("addColumn", StringComparison.Ordinal) && changeVal.IsEmpty)
            {
                if (!TryParseAddColumn(ref reader, bodyMinIndent, props, out var ac)) return false;
                change = ac;
            }
            else if (changeKey.Equals("createIndex", StringComparison.Ordinal) && changeVal.IsEmpty)
            {
                if (!TryParseCreateIndex(ref reader, bodyMinIndent, props, out var ci)) return false;
                change = ci;
            }
            else if (changeKey.Equals("insert", StringComparison.Ordinal) && changeVal.IsEmpty)
            {
                if (!TryParseInsert(ref reader, bodyMinIndent, props, out var ins)) return false;
                change = ins;
            }
            else if (changeKey.Equals("sql", StringComparison.Ordinal))
            {
                if (changeVal.IsEmpty)
                {
                    if (!TryParseSql(ref reader, bodyMinIndent, props, out var sql)) return false;
                    change = sql;
                }
                else
                {
                    if (!TryReadSimpleScalar(changeVal, props, out var sqlText)) return false;
                    change = new SqlChange { Sql = sqlText ?? string.Empty };
                }
            }
            else
            {
                return false;
            }

            if (list is not null)
            {
                list.Add(change);
            }
            else if (single is null)
            {
                single = change;
            }
            else
            {
                list = [single, change];
                single = null;
            }
        }

        changes = list is not null ? list : single is not null ? [single] : [];
        return true;
    }

    private static bool TryParseCreateTable(ref FastYamlScanner reader, int minIndent, PropertySubstitutor? props, out CreateTableChange change)
    {
        change = null!;
        string? catalogName = null;
        string? schemaName = null;
        string? tableName = null;
        string? tablespace = null;
        string? remarks = null;
        bool? ifNotExists = null;
        string? tableType = null;
        List<ColumnConfig>? columns = null;

        var hasPropIndent = false;
        var propIndent = 0;

        while (reader.PeekNextContentLine(out var indent, out var lineContent))
        {
            if (indent < minIndent) break;
            if (!hasPropIndent) { hasPropIndent = true; propIndent = indent; }
            else if (indent != propIndent) return false;
            if (IsSequenceDash(lineContent)) return false;

            reader.ConsumePeeked();
            if (!TrySplitSimpleEntry(lineContent, out var key, out var val)) return false;

            if (key.Equals("tableName", StringComparison.Ordinal)) { if (!TryReadSimpleScalar(val, props, out tableName)) return false; }
            else if (key.Equals("columns", StringComparison.Ordinal)) { if (!val.IsEmpty || !TryParseColumns(ref reader, propIndent + 1, props, out columns)) return false; }
            else if (key.Equals("catalogName", StringComparison.Ordinal)) { if (!TryReadSimpleScalar(val, props, out catalogName)) return false; }
            else if (key.Equals("schemaName", StringComparison.Ordinal)) { if (!TryReadSimpleScalar(val, props, out schemaName)) return false; }
            else if (key.Equals("tablespace", StringComparison.Ordinal)) { if (!TryReadSimpleScalar(val, props, out tablespace)) return false; }
            else if (key.Equals("remarks", StringComparison.Ordinal)) { if (!TryReadSimpleScalar(val, props, out remarks)) return false; }
            else if (key.Equals("ifNotExists", StringComparison.Ordinal)) { if (!TryReadBool(val, props, out ifNotExists)) return false; }
            else if (key.Equals("tableType", StringComparison.Ordinal)) { if (!TryReadSimpleScalar(val, props, out tableType)) return false; }
            else return false;
        }

        if (string.IsNullOrEmpty(tableName)) return false;

        change = new CreateTableChange
        {
            CatalogName = catalogName,
            SchemaName = schemaName,
            TableName = tableName,
            Tablespace = tablespace,
            Remarks = remarks,
            IfNotExists = ifNotExists,
            TableType = tableType,
            Columns = columns ?? []
        };
        return true;
    }

    private static bool TryParseAddColumn(ref FastYamlScanner reader, int minIndent, PropertySubstitutor? props, out AddColumnChange change)
    {
        change = null!;
        string? catalogName = null;
        string? schemaName = null;
        string? tableName = null;
        List<ColumnConfig>? columns = null;

        var hasPropIndent = false;
        var propIndent = 0;

        while (reader.PeekNextContentLine(out var indent, out var lineContent))
        {
            if (indent < minIndent) break;
            if (!hasPropIndent) { hasPropIndent = true; propIndent = indent; }
            else if (indent != propIndent) return false;
            if (IsSequenceDash(lineContent)) return false;

            reader.ConsumePeeked();
            if (!TrySplitSimpleEntry(lineContent, out var key, out var val)) return false;

            if (key.Equals("tableName", StringComparison.Ordinal)) { if (!TryReadSimpleScalar(val, props, out tableName)) return false; }
            else if (key.Equals("columns", StringComparison.Ordinal)) { if (!val.IsEmpty || !TryParseColumns(ref reader, propIndent + 1, props, out columns)) return false; }
            else if (key.Equals("catalogName", StringComparison.Ordinal)) { if (!TryReadSimpleScalar(val, props, out catalogName)) return false; }
            else if (key.Equals("schemaName", StringComparison.Ordinal)) { if (!TryReadSimpleScalar(val, props, out schemaName)) return false; }
            else return false;
        }

        if (string.IsNullOrEmpty(tableName)) return false;

        change = new AddColumnChange
        {
            CatalogName = catalogName,
            SchemaName = schemaName,
            TableName = tableName,
            Columns = columns ?? []
        };
        return true;
    }

    private static bool TryParseCreateIndex(ref FastYamlScanner reader, int minIndent, PropertySubstitutor? props, out CreateIndexChange change)
    {
        change = null!;
        string? catalogName = null;
        string? schemaName = null;
        string? tableName = null;
        string? indexName = null;
        string? tablespace = null;
        bool? unique = null;
        bool? clustered = null;
        string? associatedWith = null;
        List<ColumnConfig>? columns = null;

        var hasPropIndent = false;
        var propIndent = 0;

        while (reader.PeekNextContentLine(out var indent, out var lineContent))
        {
            if (indent < minIndent) break;
            if (!hasPropIndent) { hasPropIndent = true; propIndent = indent; }
            else if (indent != propIndent) return false;
            if (IsSequenceDash(lineContent)) return false;

            reader.ConsumePeeked();
            if (!TrySplitSimpleEntry(lineContent, out var key, out var val)) return false;

            if (key.Equals("tableName", StringComparison.Ordinal)) { if (!TryReadSimpleScalar(val, props, out tableName)) return false; }
            else if (key.Equals("indexName", StringComparison.Ordinal)) { if (!TryReadSimpleScalar(val, props, out indexName)) return false; }
            else if (key.Equals("columns", StringComparison.Ordinal)) { if (!val.IsEmpty || !TryParseColumns(ref reader, propIndent + 1, props, out columns)) return false; }
            else if (key.Equals("catalogName", StringComparison.Ordinal)) { if (!TryReadSimpleScalar(val, props, out catalogName)) return false; }
            else if (key.Equals("schemaName", StringComparison.Ordinal)) { if (!TryReadSimpleScalar(val, props, out schemaName)) return false; }
            else if (key.Equals("tablespace", StringComparison.Ordinal)) { if (!TryReadSimpleScalar(val, props, out tablespace)) return false; }
            else if (key.Equals("unique", StringComparison.Ordinal)) { if (!TryReadBool(val, props, out unique)) return false; }
            else if (key.Equals("clustered", StringComparison.Ordinal)) { if (!TryReadBool(val, props, out clustered)) return false; }
            else if (key.Equals("associatedWith", StringComparison.Ordinal)) { if (!TryReadSimpleScalar(val, props, out associatedWith)) return false; }
            else return false;
        }

        if (string.IsNullOrEmpty(tableName) || string.IsNullOrEmpty(indexName)) return false;

        change = new CreateIndexChange
        {
            CatalogName = catalogName,
            SchemaName = schemaName,
            TableName = tableName,
            IndexName = indexName,
            Tablespace = tablespace,
            Unique = unique,
            Clustered = clustered,
            AssociatedWith = associatedWith,
            Columns = columns ?? []
        };
        return true;
    }

    private static bool TryParseInsert(ref FastYamlScanner reader, int minIndent, PropertySubstitutor? props, out InsertChange change)
    {
        change = null!;
        string? catalogName = null;
        string? schemaName = null;
        string? tableName = null;
        string? dbms = null;
        List<ColumnConfig>? columns = null;

        var hasPropIndent = false;
        var propIndent = 0;

        while (reader.PeekNextContentLine(out var indent, out var lineContent))
        {
            if (indent < minIndent) break;
            if (!hasPropIndent) { hasPropIndent = true; propIndent = indent; }
            else if (indent != propIndent) return false;
            if (IsSequenceDash(lineContent)) return false;

            reader.ConsumePeeked();
            if (!TrySplitSimpleEntry(lineContent, out var key, out var val)) return false;

            if (key.Equals("tableName", StringComparison.Ordinal)) { if (!TryReadSimpleScalar(val, props, out tableName)) return false; }
            else if (key.Equals("columns", StringComparison.Ordinal)) { if (!val.IsEmpty || !TryParseColumns(ref reader, propIndent + 1, props, out columns)) return false; }
            else if (key.Equals("catalogName", StringComparison.Ordinal)) { if (!TryReadSimpleScalar(val, props, out catalogName)) return false; }
            else if (key.Equals("schemaName", StringComparison.Ordinal)) { if (!TryReadSimpleScalar(val, props, out schemaName)) return false; }
            else if (key.Equals("dbms", StringComparison.Ordinal)) { if (!TryReadSimpleScalar(val, props, out dbms)) return false; }
            else return false;
        }

        if (string.IsNullOrEmpty(tableName)) return false;

        change = new InsertChange
        {
            CatalogName = catalogName,
            SchemaName = schemaName,
            TableName = tableName,
            Dbms = dbms,
            Columns = columns ?? []
        };
        return true;
    }

    private static bool TryParseSql(ref FastYamlScanner reader, int minIndent, PropertySubstitutor? props, out SqlChange change)
    {
        change = null!;
        string? sql = null;
        string? dbms = null;
        var splitStatements = true;
        var stripComments = false;
        string? endDelimiter = null;
        string? comment = null;

        var hasPropIndent = false;
        var propIndent = 0;

        while (reader.PeekNextContentLine(out var indent, out var lineContent))
        {
            if (indent < minIndent) break;
            if (!hasPropIndent) { hasPropIndent = true; propIndent = indent; }
            else if (indent != propIndent) return false;
            if (IsSequenceDash(lineContent)) return false;

            reader.ConsumePeeked();
            if (!TrySplitSimpleEntry(lineContent, out var key, out var val)) return false;

            if (key.Equals("sql", StringComparison.Ordinal) || key.Equals("text", StringComparison.Ordinal)) { if (!TryReadSimpleScalar(val, props, out sql)) return false; }
            else if (key.Equals("dbms", StringComparison.Ordinal)) { if (!TryReadSimpleScalar(val, props, out dbms)) return false; }
            else if (key.Equals("splitStatements", StringComparison.Ordinal)) { if (!TryReadBool(val, props, out var b)) return false; splitStatements = b ?? true; }
            else if (key.Equals("stripComments", StringComparison.Ordinal)) { if (!TryReadBool(val, props, out var b)) return false; stripComments = b ?? false; }
            else if (key.Equals("endDelimiter", StringComparison.Ordinal)) { if (!TryReadSimpleScalar(val, props, out endDelimiter)) return false; }
            else if (key.Equals("comment", StringComparison.Ordinal)) { if (!TryReadSimpleScalar(val, props, out comment)) return false; }
            else return false;
        }

        change = new SqlChange
        {
            Sql = sql ?? string.Empty,
            Dbms = dbms,
            SplitStatements = splitStatements,
            StripComments = stripComments,
            EndDelimiter = endDelimiter,
            Comment = comment
        };
        return true;
    }

    private static bool TryParseColumns(ref FastYamlScanner reader, int minIndent, PropertySubstitutor? props, out List<ColumnConfig> columns)
    {
        columns = new List<ColumnConfig>(4);
        var hasItemIndent = false;
        var itemIndent = 0;

        while (reader.PeekNextContentLine(out var indent, out var lineContent))
        {
            if (indent < minIndent) break;
            if (!hasItemIndent) { hasItemIndent = true; itemIndent = indent; }
            else if (indent != itemIndent) return false;
            if (!IsSequenceDash(lineContent)) return false;

            reader.ConsumePeeked();
            if (!TryConsumeSequenceDash(lineContent, out var afterDash, out var dashConsumed)) return false;
            if (!TrySplitSimpleEntry(afterDash, out var colKey, out var colVal)) return false;
            if (!colKey.Equals("column", StringComparison.Ordinal) || !colVal.IsEmpty) return false;

            if (!TryParseColumn(ref reader, itemIndent + dashConsumed, props, out var col)) return false;
            columns.Add(col);
        }

        return true;
    }

    private static bool TryParseColumn(ref FastYamlScanner reader, int minIndent, PropertySubstitutor? props, out ColumnConfig column)
    {
        column = null!;
        string? name = null;
        string? type = null;
        string? value = null;
        string? valueNumeric = null;
        bool? valueBoolean = null;
        string? valueDate = null;
        string? valueComputed = null;
        string? defaultValue = null;
        string? defaultValueNumeric = null;
        bool? defaultValueBoolean = null;
        string? defaultValueDate = null;
        string? defaultValueComputed = null;
        bool? autoIncrement = null;
        string? remarks = null;
        bool? descending = null;
        ConstraintsConfig? constraints = null;

        var hasPropIndent = false;
        var propIndent = 0;

        while (reader.PeekNextContentLine(out var indent, out var lineContent))
        {
            if (indent < minIndent) break;
            if (!hasPropIndent) { hasPropIndent = true; propIndent = indent; }
            else if (indent != propIndent) return false;
            if (IsSequenceDash(lineContent)) return false;

            reader.ConsumePeeked();
            if (!TrySplitSimpleEntry(lineContent, out var key, out var val)) return false;
            if (key.Length == 0) return false;

            switch (key[0])
            {
                case 'n':
                    if (key.Equals("name", StringComparison.Ordinal)) { if (!TryReadSimpleScalar(val, props, out name)) return false; }
                    else return false;
                    break;
                case 't':
                    if (key.Equals("type", StringComparison.Ordinal)) { if (!TryReadSimpleScalar(val, props, out type)) return false; }
                    else return false;
                    break;
                case 'c':
                    if (key.Equals("constraints", StringComparison.Ordinal))
                    {
                        if (!val.IsEmpty || !TryParseConstraints(ref reader, propIndent + 1, props, out constraints)) return false;
                    }
                    else return false;
                    break;
                case 'd':
                    if (key.Equals("defaultValue", StringComparison.Ordinal)) { if (!TryReadSimpleScalar(val, props, out defaultValue)) return false; }
                    else if (key.Equals("defaultValueNumeric", StringComparison.Ordinal)) { if (!TryReadSimpleScalar(val, props, out defaultValueNumeric)) return false; }
                    else if (key.Equals("defaultValueBoolean", StringComparison.Ordinal)) { if (!TryReadBool(val, props, out defaultValueBoolean)) return false; }
                    else if (key.Equals("defaultValueDate", StringComparison.Ordinal)) { if (!TryReadSimpleScalar(val, props, out defaultValueDate)) return false; }
                    else if (key.Equals("defaultValueComputed", StringComparison.Ordinal)) { if (!TryReadSimpleScalar(val, props, out defaultValueComputed)) return false; }
                    else if (key.Equals("descending", StringComparison.Ordinal)) { if (!TryReadBool(val, props, out descending)) return false; }
                    else return false;
                    break;
                case 'v':
                    if (key.Equals("value", StringComparison.Ordinal)) { if (!TryReadSimpleScalar(val, props, out value)) return false; }
                    else if (key.Equals("valueNumeric", StringComparison.Ordinal)) { if (!TryReadSimpleScalar(val, props, out valueNumeric)) return false; }
                    else if (key.Equals("valueBoolean", StringComparison.Ordinal)) { if (!TryReadBool(val, props, out valueBoolean)) return false; }
                    else if (key.Equals("valueDate", StringComparison.Ordinal)) { if (!TryReadSimpleScalar(val, props, out valueDate)) return false; }
                    else if (key.Equals("valueComputed", StringComparison.Ordinal)) { if (!TryReadSimpleScalar(val, props, out valueComputed)) return false; }
                    else return false;
                    break;
                case 'a':
                    if (key.Equals("autoIncrement", StringComparison.Ordinal)) { if (!TryReadBool(val, props, out autoIncrement)) return false; }
                    else return false;
                    break;
                case 'r':
                    if (key.Equals("remarks", StringComparison.Ordinal)) { if (!TryReadSimpleScalar(val, props, out remarks)) return false; }
                    else return false;
                    break;
                default:
                    return false;
            }
        }

        if (string.IsNullOrEmpty(name)) return false;

        column = new ColumnConfig
        {
            Name = name,
            Type = type,
            Value = value,
            ValueNumeric = valueNumeric,
            ValueBoolean = valueBoolean,
            ValueDate = valueDate,
            ValueComputed = valueComputed,
            DefaultValue = defaultValue,
            DefaultValueNumeric = defaultValueNumeric,
            DefaultValueBoolean = defaultValueBoolean,
            DefaultValueDate = defaultValueDate,
            DefaultValueComputed = defaultValueComputed,
            AutoIncrement = autoIncrement,
            Remarks = remarks,
            Descending = descending,
            Constraints = constraints
        };
        return true;
    }

    private static bool TryParseConstraints(ref FastYamlScanner reader, int minIndent, PropertySubstitutor? props, out ConstraintsConfig constraints)
    {
        constraints = null!;
        bool? nullable = null;
        bool? primaryKey = null;
        string? primaryKeyName = null;
        bool? unique = null;
        string? uniqueConstraintName = null;
        string? foreignKeyName = null;
        string? references = null;
        string? notNullConstraintName = null;
        bool? deleteCascade = null;

        var hasPropIndent = false;
        var propIndent = 0;

        while (reader.PeekNextContentLine(out var indent, out var lineContent))
        {
            if (indent < minIndent) break;
            if (!hasPropIndent) { hasPropIndent = true; propIndent = indent; }
            else if (indent != propIndent) return false;
            if (IsSequenceDash(lineContent)) return false;

            reader.ConsumePeeked();
            if (!TrySplitSimpleEntry(lineContent, out var key, out var val)) return false;

            if (key.Equals("primaryKey", StringComparison.Ordinal)) { if (!TryReadBool(val, props, out primaryKey)) return false; }
            else if (key.Equals("nullable", StringComparison.Ordinal)) { if (!TryReadBool(val, props, out nullable)) return false; }
            else if (key.Equals("unique", StringComparison.Ordinal)) { if (!TryReadBool(val, props, out unique)) return false; }
            else if (key.Equals("primaryKeyName", StringComparison.Ordinal)) { if (!TryReadSimpleScalar(val, props, out primaryKeyName)) return false; }
            else if (key.Equals("uniqueConstraintName", StringComparison.Ordinal)) { if (!TryReadSimpleScalar(val, props, out uniqueConstraintName)) return false; }
            else if (key.Equals("foreignKeyName", StringComparison.Ordinal)) { if (!TryReadSimpleScalar(val, props, out foreignKeyName)) return false; }
            else if (key.Equals("references", StringComparison.Ordinal)) { if (!TryReadSimpleScalar(val, props, out references)) return false; }
            else if (key.Equals("notNullConstraintName", StringComparison.Ordinal)) { if (!TryReadSimpleScalar(val, props, out notNullConstraintName)) return false; }
            else if (key.Equals("deleteCascade", StringComparison.Ordinal)) { if (!TryReadBool(val, props, out deleteCascade)) return false; }
            else return false;
        }

        constraints = new ConstraintsConfig
        {
            Nullable = nullable,
            PrimaryKey = primaryKey,
            PrimaryKeyName = primaryKeyName,
            Unique = unique,
            UniqueConstraintName = uniqueConstraintName,
            ForeignKeyName = foreignKeyName,
            References = references,
            NotNullConstraintName = notNullConstraintName,
            DeleteCascade = deleteCascade
        };
        return true;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool IsSequenceDash(ReadOnlySpan<char> s) =>
        s.Length >= 2 && s[0] == '-' && (s[1] == ' ' || s[1] == '\t');

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool TryConsumeSequenceDash(ReadOnlySpan<char> s, out ReadOnlySpan<char> rest, out int consumed)
    {
        if (s.Length < 2 || s[0] != '-' || (s[1] != ' ' && s[1] != '\t'))
        {
            rest = default;
            consumed = 0;
            return false;
        }

        var idx = 1;
        while (idx < s.Length && (s[idx] == ' ' || s[idx] == '\t'))
        {
            idx++;
        }

        rest = s[idx..];
        consumed = idx;
        return rest.Length > 0;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool TrySplitSimpleEntry(ReadOnlySpan<char> line, out ReadOnlySpan<char> key, out ReadOnlySpan<char> val)
    {
        if (line.IsEmpty || line[0] is '"' or '\'' or '&' or '*' or '[' or '{' or '|' or '>')
        {
            key = default;
            val = default;
            return false;
        }

        for (var i = 0; i < line.Length; i++)
        {
            var c = line[i];
            if (c == ':')
            {
                if (i + 1 >= line.Length)
                {
                    key = line[..i].TrimEnd();
                    val = default;
                    return !key.IsEmpty;
                }

                var next = line[i + 1];
                if (next is ' ' or '\t')
                {
                    key = line[..i].TrimEnd();
                    val = StripSimpleValue(line[(i + 1)..]);
                    return !key.IsEmpty;
                }
            }
            else if (c is '#' or '"' or '\'' or '&' or '*')
            {
                key = default;
                val = default;
                return false;
            }
        }

        key = default;
        val = default;
        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static ReadOnlySpan<char> StripSimpleValue(ReadOnlySpan<char> raw)
    {
        var start = 0;
        while (start < raw.Length && (raw[start] == ' ' || raw[start] == '\t'))
        {
            start++;
        }

        var end = raw.Length;
        while (end > start && (raw[end - 1] == ' ' || raw[end - 1] == '\t'))
        {
            end--;
        }

        return raw[start..end];
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool TryReadSimpleScalar(ReadOnlySpan<char> val, PropertySubstitutor? props, out string? result)
    {
        if (val.IsEmpty)
        {
            result = null;
            return true;
        }

        var first = val[0];
        if (first is '&' or '*' or '[' or '{' or '|' or '>' or '#' or '"')
        {
            result = null;
            return false;
        }

        if (first == '\'')
        {
            if (val.Length < 2 || val[^1] != '\'')
            {
                result = null;
                return false;
            }

            var inner = val[1..^1];
            if (inner.IndexOf('\'') >= 0)
            {
                result = null;
                return false;
            }

            result = props is not null ? props.Substitute(inner.ToString()) : inner.ToString();
            return true;
        }

        // Reject inline comments inside unquoted value so fallback handles them cleanly
        var hashIdx = val.IndexOf('#');
        while (hashIdx >= 0)
        {
            if (hashIdx > 0 && (val[hashIdx - 1] == ' ' || val[hashIdx - 1] == '\t'))
            {
                result = null;
                return false;
            }

            var nextRel = val[(hashIdx + 1)..].IndexOf('#');
            hashIdx = nextRel < 0 ? -1 : hashIdx + 1 + nextRel;
        }

        if (val.Length == 1 && first == '~')
        {
            result = null;
            return true;
        }

        if (val.Length == 4 &&
            (val.Equals("null", StringComparison.Ordinal) ||
             val.Equals("Null", StringComparison.Ordinal) ||
             val.Equals("NULL", StringComparison.Ordinal)))
        {
            result = null;
            return true;
        }

        var str = val.ToString();
        result = props is not null ? props.Substitute(str) : str;
        return true;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool TryReadBool(ReadOnlySpan<char> val, PropertySubstitutor? props, out bool? result)
    {
        if (val.IsEmpty)
        {
            result = null;
            return true;
        }

        if (props is null)
        {
            if (val.Length == 4 && val.Equals("true", StringComparison.OrdinalIgnoreCase))
            {
                result = true;
                return true;
            }

            if (val.Length == 5 && val.Equals("false", StringComparison.OrdinalIgnoreCase))
            {
                result = false;
                return true;
            }
        }

        if (!TryReadSimpleScalar(val, props, out var str))
        {
            result = null;
            return false;
        }

        if (str is null)
        {
            result = null;
            return true;
        }

        var parsed = StructuredNode.ParseBoolSpan(str.AsSpan());
        if (parsed.HasValue)
        {
            result = parsed.Value;
            return true;
        }

        result = null;
        return false;
    }

    private ref struct FastYamlScanner
    {
        private readonly ReadOnlySpan<char> _span;
        private int _pos;
        private bool _hasPeeked;
        private int _peekIndent;
        private int _peekStart;
        private int _peekLength;

        public FastYamlScanner(string content)
        {
            var span = content.AsSpan();
            if (span.Length > 0 && span[0] == '\uFEFF')
            {
                span = span[1..];
            }

            _span = span;
            _pos = 0;
            _hasPeeked = false;
            _peekIndent = 0;
            _peekStart = 0;
            _peekLength = 0;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool PeekNextContentLine(out int indent, out ReadOnlySpan<char> content)
        {
            if (_hasPeeked)
            {
                indent = _peekIndent;
                content = _span.Slice(_peekStart, _peekLength);
                return true;
            }

            if (MoveNextContentLineInternal(out indent, out var start, out var length))
            {
                _hasPeeked = true;
                _peekIndent = indent;
                _peekStart = start;
                _peekLength = length;
                content = _span.Slice(start, length);
                return true;
            }

            content = default;
            return false;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void ConsumePeeked() => _hasPeeked = false;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool MoveNextContentLine(out int indent, out ReadOnlySpan<char> content)
        {
            if (_hasPeeked)
            {
                _hasPeeked = false;
                indent = _peekIndent;
                content = _span.Slice(_peekStart, _peekLength);
                return true;
            }

            if (MoveNextContentLineInternal(out indent, out var start, out var length))
            {
                content = _span.Slice(start, length);
                return true;
            }

            content = default;
            return false;
        }

        private bool MoveNextContentLineInternal(out int indent, out int start, out int length)
        {
            var span = _span;
            var len = span.Length;
            var pos = _pos;

            while (pos < len)
            {
                var ind = 0;
                while (pos < len && span[pos] == ' ')
                {
                    ind++;
                    pos++;
                }

                if (pos >= len)
                {
                    _pos = len;
                    break;
                }

                var c = span[pos];
                if (c == '\n')
                {
                    pos++;
                    continue;
                }

                if (c == '\r')
                {
                    pos += (pos + 1 < len && span[pos + 1] == '\n') ? 2 : 1;
                    continue;
                }

                var lineStart = pos;
                // Find end of line using SIMD scan
                var nlRel = span[pos..].IndexOfAny('\r', '\n');
                var lineEnd = nlRel < 0 ? len : pos + nlRel;
                pos = lineEnd;
                if (pos < len)
                {
                    pos += (span[pos] == '\r' && pos + 1 < len && span[pos + 1] == '\n') ? 2 : 1;
                }

                // Skip whitespace-only or comment lines (fast path when first non-space char is normal content)
                var firstChar = span[lineStart];
                if (firstChar == '#')
                {
                    continue;
                }

                if (firstChar == '\t')
                {
                    var trimmedStart = lineStart + 1;
                    while (trimmedStart < lineEnd && (span[trimmedStart] == ' ' || span[trimmedStart] == '\t'))
                    {
                        trimmedStart++;
                    }

                    if (trimmedStart == lineEnd || span[trimmedStart] == '#')
                    {
                        continue;
                    }
                }

                _pos = pos;
                indent = ind;
                start = lineStart;
                length = lineEnd - lineStart;
                return true;
            }

            _pos = len;
            indent = 0;
            start = 0;
            length = 0;
            return false;
        }
    }
}
