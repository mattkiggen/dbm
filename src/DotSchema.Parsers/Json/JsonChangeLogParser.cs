using System.Buffers;
using System.Globalization;
using System.Text;
using System.Text.Json;
using DotSchema.Core.Abstractions;
using DotSchema.Core.Changes;
using DotSchema.Core.Exceptions;
using DotSchema.Core.Expressions;
using DotSchema.Core.Model;
using DotSchema.Core.Preconditions;
using DotSchema.Parsers.Common;

namespace DotSchema.Parsers.Json;

public sealed class JsonChangeLogParser : IChangeLogParser
{
    private static readonly string[] Extensions = [".json"];

    private static readonly JsonReaderOptions ReaderOptions = new()
    {
        AllowTrailingCommas = true,
        CommentHandling = JsonCommentHandling.Skip
    };

    public IReadOnlyList<string> SupportedExtensions => Extensions;

    public bool CanParse(string filePath)
    {
        var ext = Path.GetExtension(filePath);
        return string.Equals(ext, ".json", StringComparison.OrdinalIgnoreCase);
    }

    public DatabaseChangeLog Parse(string filePath, string content, PropertySubstitutor? properties = null)
    {
        var text = content ?? string.Empty;
        var maxBytes = Encoding.UTF8.GetMaxByteCount(text.Length);
        var buffer = ArrayPool<byte>.Shared.Rent(maxBytes);
        try
        {
            var bytesWritten = Encoding.UTF8.GetBytes(text, buffer);
            var reader = new Utf8JsonReader(buffer.AsSpan(0, bytesWritten), ReaderOptions);
            return ParseRoot(ref reader, filePath, text.Length, properties);
        }
        catch (JsonException ex)
        {
            var line = ex.LineNumber.HasValue ? (int)(ex.LineNumber.Value + 1) : (int?)null;
            throw new ChangeLogParseException($"Invalid JSON: {ex.Message}", filePath, line, ex);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    private static DatabaseChangeLog ParseRoot(
        ref Utf8JsonReader reader,
        string filePath,
        int contentLength,
        PropertySubstitutor? props)
    {
        if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject)
        {
            throw new ChangeLogParseException("Expected top-level 'databaseChangeLog' array.", filePath);
        }

        string? logicalFilePath = null;
        ObjectQuotingStrategy? quotingStrategy = null;
        string? context = null;
        string? labels = null;
        PreconditionSet? preconditions = null;
        List<PropertyDefinition>? properties = null;
        List<ChangeSet>? changeSets = null;
        List<IncludeDirective>? includes = null;
        List<IncludeAllDirective>? includeAlls = null;
        List<ModifySqlRule>? modifySqlRules = null;
        var foundChangeLog = false;

        while (reader.Read())
        {
            if (reader.TokenType == JsonTokenType.EndObject)
            {
                break;
            }

            if (reader.TokenType != JsonTokenType.PropertyName)
            {
                continue;
            }

            if (reader.ValueTextEquals("databaseChangeLog"u8) ||
                string.Equals(reader.GetString(), "databaseChangeLog", StringComparison.OrdinalIgnoreCase))
            {
                foundChangeLog = true;
                if (!reader.Read() || reader.TokenType != JsonTokenType.StartArray)
                {
                    throw new ChangeLogParseException("Expected top-level 'databaseChangeLog' array.", filePath);
                }

                changeSets = new List<ChangeSet>(Math.Clamp(contentLength / 400, 4, 500_000));

                while (reader.Read())
                {
                    if (reader.TokenType == JsonTokenType.EndArray)
                    {
                        break;
                    }

                    if (reader.TokenType != JsonTokenType.StartObject)
                    {
                        reader.Skip();
                        continue;
                    }

                    while (reader.Read())
                    {
                        if (reader.TokenType == JsonTokenType.EndObject)
                        {
                            break;
                        }

                        if (reader.TokenType != JsonTokenType.PropertyName)
                        {
                            continue;
                        }

                        if (reader.ValueTextEquals("changeSet"u8))
                        {
                            if (reader.Read())
                            {
                                changeSets.Add(ParseChangeSet(ref reader, filePath, logicalFilePath, props));
                            }
                        }
                        else
                        {
                            var entryKey = reader.GetString() ?? string.Empty;
                            if (!reader.Read())
                            {
                                break;
                            }

                            if (string.Equals(entryKey, "changeSet", StringComparison.OrdinalIgnoreCase))
                            {
                                changeSets.Add(ParseChangeSet(ref reader, filePath, logicalFilePath, props));
                            }
                            else if (string.Equals(entryKey, "logicalFilePath", StringComparison.OrdinalIgnoreCase))
                            {
                                logicalFilePath = ReadScalarAsString(ref reader, props);
                            }
                            else if (string.Equals(entryKey, "objectQuotingStrategy", StringComparison.OrdinalIgnoreCase))
                            {
                                quotingStrategy = ExecTypeExtensions.ParseObjectQuotingStrategy(ReadScalarAsString(ref reader, props));
                            }
                            else if (string.Equals(entryKey, "context", StringComparison.OrdinalIgnoreCase) ||
                                     string.Equals(entryKey, "contextFilter", StringComparison.OrdinalIgnoreCase))
                            {
                                context = ReadScalarAsString(ref reader, props);
                            }
                            else if (string.Equals(entryKey, "labels", StringComparison.OrdinalIgnoreCase))
                            {
                                labels = ReadScalarAsString(ref reader, props);
                            }
                            else if (string.Equals(entryKey, "property", StringComparison.OrdinalIgnoreCase))
                            {
                                (properties ??= []).Add(ChangeModelMapper.ParseProperty(ReadNode(ref reader), props));
                            }
                            else if (string.Equals(entryKey, "preconditions", StringComparison.OrdinalIgnoreCase))
                            {
                                preconditions = PreconditionModelCodec.ParseSet(ReadNode(ref reader), filePath, props);
                            }
                            else if (string.Equals(entryKey, "include", StringComparison.OrdinalIgnoreCase))
                            {
                                (includes ??= []).Add(ChangeModelMapper.ParseInclude(ReadNode(ref reader), filePath, props));
                            }
                            else if (string.Equals(entryKey, "includeAll", StringComparison.OrdinalIgnoreCase))
                            {
                                (includeAlls ??= []).Add(ChangeModelMapper.ParseIncludeAll(ReadNode(ref reader), filePath, props));
                            }
                            else if (string.Equals(entryKey, "modifySql", StringComparison.OrdinalIgnoreCase))
                            {
                                (modifySqlRules ??= []).AddRange(ChangeModelMapper.ParseModifySqlRules(ReadNode(ref reader), filePath, props));
                            }
                            else
                            {
                                throw new ChangeLogParseException($"Unknown databaseChangeLog entry '{entryKey}'.", filePath);
                            }
                        }
                    }
                }
            }
            else
            {
                reader.Read();
                reader.Skip();
            }
        }

        if (!foundChangeLog || changeSets is null)
        {
            throw new ChangeLogParseException("Expected top-level 'databaseChangeLog' array.", filePath);
        }

        return new DatabaseChangeLog
        {
            FilePath = filePath,
            PhysicalFilePath = filePath,
            LogicalFilePath = logicalFilePath,
            ObjectQuotingStrategy = quotingStrategy,
            Context = context,
            Labels = labels,
            Properties = properties ?? (IReadOnlyList<PropertyDefinition>)[],
            Preconditions = preconditions,
            ChangeSets = changeSets,
            Includes = includes ?? (IReadOnlyList<IncludeDirective>)[],
            IncludeAlls = includeAlls ?? (IReadOnlyList<IncludeAllDirective>)[],
            ModifySqlRules = modifySqlRules ?? (IReadOnlyList<ModifySqlRule>)[]
        };
    }

    private static ChangeSet ParseChangeSet(
        ref Utf8JsonReader reader,
        string filePath,
        string? changeLogLogicalFilePath,
        PropertySubstitutor? props)
    {
        if (reader.TokenType != JsonTokenType.StartObject)
        {
            throw new ChangeLogParseException("Expected object for 'changeSet'.", filePath);
        }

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
        List<string>? validCheckSums = null;
        PreconditionSet? preconditions = null;
        IReadOnlyList<ChangeBase> changes = [];
        List<RollbackDefinition>? rollbacks = null;
        List<ModifySqlRule>? modifySqlRules = null;

        while (reader.Read())
        {
            if (reader.TokenType == JsonTokenType.EndObject)
            {
                break;
            }

            if (reader.TokenType != JsonTokenType.PropertyName)
            {
                continue;
            }

            if (reader.ValueTextEquals("id"u8))
            {
                reader.Read();
                id = ReadScalarAsString(ref reader, props);
            }
            else if (reader.ValueTextEquals("author"u8))
            {
                reader.Read();
                author = ReadScalarAsString(ref reader, props);
            }
            else if (reader.ValueTextEquals("contextFilter"u8))
            {
                reader.Read();
                contextFilter = ReadScalarAsString(ref reader, props);
            }
            else if (reader.ValueTextEquals("labels"u8))
            {
                reader.Read();
                labels = ReadScalarAsString(ref reader, props);
            }
            else if (reader.ValueTextEquals("changes"u8))
            {
                reader.Read();
                changes = ParseChangesArray(ref reader, filePath, props);
            }
            else if (reader.ValueTextEquals("context"u8))
            {
                reader.Read();
                context = ReadScalarAsString(ref reader, props);
            }
            else if (reader.ValueTextEquals("dbms"u8))
            {
                reader.Read();
                dbms = ReadScalarAsString(ref reader, props);
            }
            else if (reader.ValueTextEquals("comment"u8))
            {
                reader.Read();
                comment = ReadScalarAsString(ref reader, props);
            }
            else if (reader.ValueTextEquals("logicalFilePath"u8))
            {
                reader.Read();
                logicalFilePath = ReadScalarAsString(ref reader, props);
            }
            else if (reader.ValueTextEquals("runAlways"u8))
            {
                reader.Read();
                runAlways = ReadBool(ref reader, props) ?? false;
            }
            else if (reader.ValueTextEquals("runOnChange"u8))
            {
                reader.Read();
                runOnChange = ReadBool(ref reader, props) ?? false;
            }
            else if (reader.ValueTextEquals("failOnError"u8))
            {
                reader.Read();
                failOnError = ReadBool(ref reader, props) ?? true;
            }
            else if (reader.ValueTextEquals("runInTransaction"u8))
            {
                reader.Read();
                runInTransaction = ReadBool(ref reader, props) ?? true;
            }
            else if (reader.ValueTextEquals("ignore"u8))
            {
                reader.Read();
                ignore = ReadBool(ref reader, props) ?? false;
            }
            else if (reader.ValueTextEquals("onValidationFail"u8))
            {
                reader.Read();
                onValidationFail = ChangeModelMapper.ParseOnValidationFail(ReadScalarAsString(ref reader, props));
            }
            else if (reader.ValueTextEquals("runOrder"u8))
            {
                reader.Read();
                runOrder = ChangeModelMapper.ParseRunOrder(ReadScalarAsString(ref reader, props));
            }
            else if (reader.ValueTextEquals("objectQuotingStrategy"u8))
            {
                reader.Read();
                oqsText = ReadScalarAsString(ref reader, props);
            }
            else if (reader.ValueTextEquals("created"u8))
            {
                reader.Read();
                created = ReadScalarAsString(ref reader, props);
            }
            else if (reader.ValueTextEquals("runWith"u8))
            {
                reader.Read();
                runWith = ReadScalarAsString(ref reader, props);
            }
            else
            {
                var propName = reader.GetString() ?? string.Empty;
                if (!reader.Read())
                {
                    break;
                }

                if (string.Equals(propName, "validCheckSum", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(propName, "validCheckSums", StringComparison.OrdinalIgnoreCase))
                {
                    validCheckSums ??= [];
                    ReadValidCheckSums(ref reader, validCheckSums, props);
                }
                else if (string.Equals(propName, "preConditions", StringComparison.OrdinalIgnoreCase))
                {
                    preconditions = PreconditionModelCodec.ParseSet(ReadNode(ref reader), filePath, props);
                }
                else if (string.Equals(propName, "rollback", StringComparison.OrdinalIgnoreCase))
                {
                    (rollbacks ??= []).Add(ChangeModelMapper.ParseRollback(ReadNode(ref reader), filePath, props));
                }
                else if (string.Equals(propName, "rollbacks", StringComparison.OrdinalIgnoreCase))
                {
                    var rbNode = ReadNode(ref reader);
                    if (rbNode.Kind == StructuredNodeKind.Array && rbNode.Items is not null)
                    {
                        rollbacks ??= new List<RollbackDefinition>(rbNode.Items.Count);
                        for (var i = 0; i < rbNode.Items.Count; i++)
                        {
                            rollbacks.Add(ChangeModelMapper.ParseRollback(rbNode.Items[i], filePath, props));
                        }
                    }
                }
                else if (string.Equals(propName, "modifySql", StringComparison.OrdinalIgnoreCase))
                {
                    modifySqlRules = ChangeModelMapper.ParseModifySqlRules(ReadNode(ref reader), filePath, props);
                }
                else if (string.Equals(propName, "id", StringComparison.OrdinalIgnoreCase))
                {
                    id = ReadScalarAsString(ref reader, props);
                }
                else if (string.Equals(propName, "author", StringComparison.OrdinalIgnoreCase))
                {
                    author = ReadScalarAsString(ref reader, props);
                }
                else if (string.Equals(propName, "changes", StringComparison.OrdinalIgnoreCase))
                {
                    changes = ParseChangesArray(ref reader, filePath, props);
                }
                else if (string.Equals(propName, "contextFilter", StringComparison.OrdinalIgnoreCase))
                {
                    contextFilter = ReadScalarAsString(ref reader, props);
                }
                else if (string.Equals(propName, "context", StringComparison.OrdinalIgnoreCase))
                {
                    context = ReadScalarAsString(ref reader, props);
                }
                else if (string.Equals(propName, "labels", StringComparison.OrdinalIgnoreCase))
                {
                    labels = ReadScalarAsString(ref reader, props);
                }
                else
                {
                    reader.Skip();
                }
            }
        }

        if (string.IsNullOrEmpty(id))
        {
            throw new ChangeLogParseException("Missing required property 'id' in 'changeSet'.", filePath);
        }

        if (string.IsNullOrEmpty(author))
        {
            throw new ChangeLogParseException("Missing required property 'author' in 'changeSet'.", filePath);
        }

        ObjectQuotingStrategy? oqs = string.IsNullOrWhiteSpace(oqsText)
            ? null
            : ExecTypeExtensions.ParseObjectQuotingStrategy(oqsText);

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

    private static IReadOnlyList<ChangeBase> ParseChangesArray(ref Utf8JsonReader reader, string filePath, PropertySubstitutor? props)
    {
        if (reader.TokenType != JsonTokenType.StartArray)
        {
            reader.Skip();
            return [];
        }

        ChangeBase? single = null;
        List<ChangeBase>? list = null;

        while (reader.Read())
        {
            if (reader.TokenType == JsonTokenType.EndArray)
            {
                break;
            }

            if (reader.TokenType != JsonTokenType.StartObject)
            {
                reader.Skip();
                continue;
            }

            while (reader.Read())
            {
                if (reader.TokenType == JsonTokenType.EndObject)
                {
                    break;
                }

                if (reader.TokenType != JsonTokenType.PropertyName)
                {
                    continue;
                }

                ChangeBase change;
                if (reader.ValueTextEquals("createTable"u8))
                {
                    reader.Read();
                    change = ParseCreateTable(ref reader, filePath, props);
                }
                else if (reader.ValueTextEquals("addColumn"u8))
                {
                    reader.Read();
                    change = ParseAddColumn(ref reader, filePath, props);
                }
                else if (reader.ValueTextEquals("createIndex"u8))
                {
                    reader.Read();
                    change = ParseCreateIndex(ref reader, filePath, props);
                }
                else if (reader.ValueTextEquals("insert"u8))
                {
                    reader.Read();
                    change = ParseInsert(ref reader, filePath, props);
                }
                else if (reader.ValueTextEquals("sql"u8))
                {
                    reader.Read();
                    change = ParseSql(ref reader, props);
                }
                else
                {
                    var changeName = reader.GetString() ?? string.Empty;
                    reader.Read();
                    change = ChangeModelMapper.ParseChange(changeName, ReadNode(ref reader), filePath, props);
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
        }

        return list is not null ? list : single is not null ? [single] : [];
    }

    private static CreateTableChange ParseCreateTable(ref Utf8JsonReader reader, string filePath, PropertySubstitutor? props)
    {
        if (reader.TokenType != JsonTokenType.StartObject)
        {
            return (CreateTableChange)ChangeModelMapper.ParseChange("createTable", ReadNode(ref reader), filePath, props);
        }

        string? catalogName = null;
        string? schemaName = null;
        string? tableName = null;
        string? tablespace = null;
        string? remarks = null;
        bool? ifNotExists = null;
        string? tableType = null;
        List<ColumnConfig>? columns = null;

        while (reader.Read())
        {
            if (reader.TokenType == JsonTokenType.EndObject) break;
            if (reader.TokenType != JsonTokenType.PropertyName) continue;

            if (reader.ValueTextEquals("tableName"u8))
            {
                reader.Read();
                tableName = ReadScalarAsString(ref reader, props);
            }
            else if (reader.ValueTextEquals("columns"u8))
            {
                reader.Read();
                columns = ParseColumnsArray(ref reader, filePath, props);
            }
            else if (reader.ValueTextEquals("catalogName"u8))
            {
                reader.Read();
                catalogName = ReadScalarAsString(ref reader, props);
            }
            else if (reader.ValueTextEquals("schemaName"u8))
            {
                reader.Read();
                schemaName = ReadScalarAsString(ref reader, props);
            }
            else if (reader.ValueTextEquals("tablespace"u8))
            {
                reader.Read();
                tablespace = ReadScalarAsString(ref reader, props);
            }
            else if (reader.ValueTextEquals("remarks"u8))
            {
                reader.Read();
                remarks = ReadScalarAsString(ref reader, props);
            }
            else if (reader.ValueTextEquals("ifNotExists"u8))
            {
                reader.Read();
                ifNotExists = ReadBool(ref reader, props);
            }
            else if (reader.ValueTextEquals("tableType"u8))
            {
                reader.Read();
                tableType = ReadScalarAsString(ref reader, props);
            }
            else
            {
                reader.Read();
                reader.Skip();
            }
        }

        if (string.IsNullOrEmpty(tableName))
        {
            throw new ChangeLogParseException("Missing required property 'tableName' in 'createTable'.", filePath);
        }

        return new CreateTableChange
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
    }

    private static AddColumnChange ParseAddColumn(ref Utf8JsonReader reader, string filePath, PropertySubstitutor? props)
    {
        if (reader.TokenType != JsonTokenType.StartObject)
        {
            return (AddColumnChange)ChangeModelMapper.ParseChange("addColumn", ReadNode(ref reader), filePath, props);
        }

        string? catalogName = null;
        string? schemaName = null;
        string? tableName = null;
        List<ColumnConfig>? columns = null;

        while (reader.Read())
        {
            if (reader.TokenType == JsonTokenType.EndObject) break;
            if (reader.TokenType != JsonTokenType.PropertyName) continue;

            if (reader.ValueTextEquals("tableName"u8))
            {
                reader.Read();
                tableName = ReadScalarAsString(ref reader, props);
            }
            else if (reader.ValueTextEquals("columns"u8))
            {
                reader.Read();
                columns = ParseColumnsArray(ref reader, filePath, props);
            }
            else if (reader.ValueTextEquals("catalogName"u8))
            {
                reader.Read();
                catalogName = ReadScalarAsString(ref reader, props);
            }
            else if (reader.ValueTextEquals("schemaName"u8))
            {
                reader.Read();
                schemaName = ReadScalarAsString(ref reader, props);
            }
            else
            {
                reader.Read();
                reader.Skip();
            }
        }

        if (string.IsNullOrEmpty(tableName))
        {
            throw new ChangeLogParseException("Missing required property 'tableName' in 'addColumn'.", filePath);
        }

        return new AddColumnChange
        {
            CatalogName = catalogName,
            SchemaName = schemaName,
            TableName = tableName,
            Columns = columns ?? []
        };
    }

    private static CreateIndexChange ParseCreateIndex(ref Utf8JsonReader reader, string filePath, PropertySubstitutor? props)
    {
        if (reader.TokenType != JsonTokenType.StartObject)
        {
            return (CreateIndexChange)ChangeModelMapper.ParseChange("createIndex", ReadNode(ref reader), filePath, props);
        }

        string? catalogName = null;
        string? schemaName = null;
        string? tableName = null;
        string? indexName = null;
        string? tablespace = null;
        bool? unique = null;
        bool? clustered = null;
        string? associatedWith = null;
        List<ColumnConfig>? columns = null;

        while (reader.Read())
        {
            if (reader.TokenType == JsonTokenType.EndObject) break;
            if (reader.TokenType != JsonTokenType.PropertyName) continue;

            if (reader.ValueTextEquals("tableName"u8))
            {
                reader.Read();
                tableName = ReadScalarAsString(ref reader, props);
            }
            else if (reader.ValueTextEquals("indexName"u8))
            {
                reader.Read();
                indexName = ReadScalarAsString(ref reader, props);
            }
            else if (reader.ValueTextEquals("columns"u8))
            {
                reader.Read();
                columns = ParseColumnsArray(ref reader, filePath, props);
            }
            else if (reader.ValueTextEquals("catalogName"u8))
            {
                reader.Read();
                catalogName = ReadScalarAsString(ref reader, props);
            }
            else if (reader.ValueTextEquals("schemaName"u8))
            {
                reader.Read();
                schemaName = ReadScalarAsString(ref reader, props);
            }
            else if (reader.ValueTextEquals("tablespace"u8))
            {
                reader.Read();
                tablespace = ReadScalarAsString(ref reader, props);
            }
            else if (reader.ValueTextEquals("unique"u8))
            {
                reader.Read();
                unique = ReadBool(ref reader, props);
            }
            else if (reader.ValueTextEquals("clustered"u8))
            {
                reader.Read();
                clustered = ReadBool(ref reader, props);
            }
            else if (reader.ValueTextEquals("associatedWith"u8))
            {
                reader.Read();
                associatedWith = ReadScalarAsString(ref reader, props);
            }
            else
            {
                reader.Read();
                reader.Skip();
            }
        }

        if (string.IsNullOrEmpty(tableName))
        {
            throw new ChangeLogParseException("Missing required property 'tableName' in 'createIndex'.", filePath);
        }

        if (string.IsNullOrEmpty(indexName))
        {
            throw new ChangeLogParseException("Missing required property 'indexName' in 'createIndex'.", filePath);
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
            Columns = columns ?? []
        };
    }

    private static InsertChange ParseInsert(ref Utf8JsonReader reader, string filePath, PropertySubstitutor? props)
    {
        if (reader.TokenType != JsonTokenType.StartObject)
        {
            return (InsertChange)ChangeModelMapper.ParseChange("insert", ReadNode(ref reader), filePath, props);
        }

        string? catalogName = null;
        string? schemaName = null;
        string? tableName = null;
        string? dbms = null;
        List<ColumnConfig>? columns = null;

        while (reader.Read())
        {
            if (reader.TokenType == JsonTokenType.EndObject) break;
            if (reader.TokenType != JsonTokenType.PropertyName) continue;

            if (reader.ValueTextEquals("tableName"u8))
            {
                reader.Read();
                tableName = ReadScalarAsString(ref reader, props);
            }
            else if (reader.ValueTextEquals("columns"u8))
            {
                reader.Read();
                columns = ParseColumnsArray(ref reader, filePath, props);
            }
            else if (reader.ValueTextEquals("catalogName"u8))
            {
                reader.Read();
                catalogName = ReadScalarAsString(ref reader, props);
            }
            else if (reader.ValueTextEquals("schemaName"u8))
            {
                reader.Read();
                schemaName = ReadScalarAsString(ref reader, props);
            }
            else if (reader.ValueTextEquals("dbms"u8))
            {
                reader.Read();
                dbms = ReadScalarAsString(ref reader, props);
            }
            else
            {
                reader.Read();
                reader.Skip();
            }
        }

        if (string.IsNullOrEmpty(tableName))
        {
            throw new ChangeLogParseException("Missing required property 'tableName' in 'insert'.", filePath);
        }

        return new InsertChange
        {
            CatalogName = catalogName,
            SchemaName = schemaName,
            TableName = tableName,
            Dbms = dbms,
            Columns = columns ?? []
        };
    }

    private static SqlChange ParseSql(ref Utf8JsonReader reader, PropertySubstitutor? props)
    {
        if (reader.TokenType == JsonTokenType.String)
        {
            return new SqlChange { Sql = ReadScalarAsString(ref reader, props) ?? string.Empty };
        }

        if (reader.TokenType != JsonTokenType.StartObject)
        {
            reader.Skip();
            return new SqlChange { Sql = string.Empty };
        }

        string? sql = null;
        string? text = null;
        string? dbms = null;
        var splitStatements = true;
        var stripComments = false;
        string? endDelimiter = null;
        string? comment = null;

        while (reader.Read())
        {
            if (reader.TokenType == JsonTokenType.EndObject) break;
            if (reader.TokenType != JsonTokenType.PropertyName) continue;

            if (reader.ValueTextEquals("sql"u8))
            {
                reader.Read();
                sql = ReadScalarAsString(ref reader, props);
            }
            else if (reader.ValueTextEquals("text"u8))
            {
                reader.Read();
                text = ReadScalarAsString(ref reader, props);
            }
            else if (reader.ValueTextEquals("dbms"u8))
            {
                reader.Read();
                dbms = ReadScalarAsString(ref reader, props);
            }
            else if (reader.ValueTextEquals("splitStatements"u8))
            {
                reader.Read();
                splitStatements = ReadBool(ref reader, props) ?? true;
            }
            else if (reader.ValueTextEquals("stripComments"u8))
            {
                reader.Read();
                stripComments = ReadBool(ref reader, props) ?? false;
            }
            else if (reader.ValueTextEquals("endDelimiter"u8))
            {
                reader.Read();
                endDelimiter = ReadScalarAsString(ref reader, props);
            }
            else if (reader.ValueTextEquals("comment"u8))
            {
                reader.Read();
                comment = ReadScalarAsString(ref reader, props);
            }
            else
            {
                reader.Read();
                reader.Skip();
            }
        }

        return new SqlChange
        {
            Sql = sql ?? text ?? string.Empty,
            Dbms = dbms,
            SplitStatements = splitStatements,
            StripComments = stripComments,
            EndDelimiter = endDelimiter,
            Comment = comment
        };
    }

    private static List<ColumnConfig> ParseColumnsArray(ref Utf8JsonReader reader, string filePath, PropertySubstitutor? props)
    {
        if (reader.TokenType != JsonTokenType.StartArray)
        {
            if (reader.TokenType == JsonTokenType.StartObject)
            {
                return [ParseWrappedOrDirectColumn(ref reader, filePath, props)];
            }

            reader.Skip();
            return [];
        }

        var list = new List<ColumnConfig>(4);
        while (reader.Read())
        {
            if (reader.TokenType == JsonTokenType.EndArray) break;
            if (reader.TokenType == JsonTokenType.StartObject)
            {
                list.Add(ParseWrappedOrDirectColumn(ref reader, filePath, props));
            }
            else
            {
                reader.Skip();
            }
        }

        return list;
    }

    private static ColumnConfig ParseWrappedOrDirectColumn(ref Utf8JsonReader reader, string filePath, PropertySubstitutor? props)
    {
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
        ConstraintsConfig? constraints = null;
        string? beforeColumn = null;
        string? afterColumn = null;
        int? position = null;

        ColumnConfig? wrappedColumn = null;

        while (reader.Read())
        {
            if (reader.TokenType == JsonTokenType.EndObject) break;
            if (reader.TokenType != JsonTokenType.PropertyName) continue;

            if (reader.ValueTextEquals("column"u8))
            {
                reader.Read();
                wrappedColumn = ParseWrappedOrDirectColumn(ref reader, filePath, props);
            }
            else if (reader.ValueTextEquals("name"u8))
            {
                reader.Read();
                name = ReadScalarAsString(ref reader, props);
            }
            else if (reader.ValueTextEquals("type"u8))
            {
                reader.Read();
                type = ReadScalarAsString(ref reader, props);
            }
            else if (reader.ValueTextEquals("constraints"u8))
            {
                reader.Read();
                constraints = ParseConstraints(ref reader, props);
            }
            else if (reader.ValueTextEquals("defaultValue"u8))
            {
                reader.Read();
                defaultValue = ReadScalarAsString(ref reader, props);
            }
            else if (reader.ValueTextEquals("defaultValueNumeric"u8))
            {
                reader.Read();
                defaultValueNumeric = ReadScalarAsString(ref reader, props);
            }
            else if (reader.ValueTextEquals("defaultValueBoolean"u8))
            {
                reader.Read();
                defaultValueBoolean = ReadBool(ref reader, props);
            }
            else if (reader.ValueTextEquals("value"u8))
            {
                reader.Read();
                value = ReadScalarAsString(ref reader, props);
            }
            else if (reader.ValueTextEquals("valueNumeric"u8))
            {
                reader.Read();
                valueNumeric = ReadScalarAsString(ref reader, props);
            }
            else if (reader.ValueTextEquals("valueBoolean"u8))
            {
                reader.Read();
                valueBoolean = ReadBool(ref reader, props);
            }
            else if (reader.ValueTextEquals("valueDate"u8))
            {
                reader.Read();
                valueDate = ReadScalarAsString(ref reader, props);
            }
            else if (reader.ValueTextEquals("valueComputed"u8))
            {
                reader.Read();
                valueComputed = ReadScalarAsString(ref reader, props);
            }
            else if (reader.ValueTextEquals("valueSequenceNext"u8))
            {
                reader.Read();
                valueSequenceNext = ReadScalarAsString(ref reader, props);
            }
            else if (reader.ValueTextEquals("valueSequenceCurrent"u8))
            {
                reader.Read();
                valueSequenceCurrent = ReadScalarAsString(ref reader, props);
            }
            else if (reader.ValueTextEquals("valueBlobFile"u8))
            {
                reader.Read();
                valueBlobFile = ReadScalarAsString(ref reader, props);
            }
            else if (reader.ValueTextEquals("valueClobFile"u8))
            {
                reader.Read();
                valueClobFile = ReadScalarAsString(ref reader, props);
            }
            else if (reader.ValueTextEquals("defaultValueDate"u8))
            {
                reader.Read();
                defaultValueDate = ReadScalarAsString(ref reader, props);
            }
            else if (reader.ValueTextEquals("defaultValueComputed"u8))
            {
                reader.Read();
                defaultValueComputed = ReadScalarAsString(ref reader, props);
            }
            else if (reader.ValueTextEquals("defaultValueSequenceNext"u8))
            {
                reader.Read();
                defaultValueSequenceNext = ReadScalarAsString(ref reader, props);
            }
            else if (reader.ValueTextEquals("defaultValueConstraintName"u8))
            {
                reader.Read();
                defaultValueConstraintName = ReadScalarAsString(ref reader, props);
            }
            else if (reader.ValueTextEquals("autoIncrement"u8))
            {
                reader.Read();
                autoIncrement = ReadBool(ref reader, props);
            }
            else if (reader.ValueTextEquals("startWith"u8))
            {
                reader.Read();
                startWith = ReadInt64(ref reader, "startWith", props);
            }
            else if (reader.ValueTextEquals("incrementBy"u8))
            {
                reader.Read();
                incrementBy = ReadInt64(ref reader, "incrementBy", props);
            }
            else if (reader.ValueTextEquals("generationType"u8))
            {
                reader.Read();
                generationType = ReadScalarAsString(ref reader, props);
            }
            else if (reader.ValueTextEquals("defaultOnNull"u8))
            {
                reader.Read();
                defaultOnNull = ReadBool(ref reader, props);
            }
            else if (reader.ValueTextEquals("remarks"u8))
            {
                reader.Read();
                remarks = ReadScalarAsString(ref reader, props);
            }
            else if (reader.ValueTextEquals("encoding"u8))
            {
                reader.Read();
                encoding = ReadScalarAsString(ref reader, props);
            }
            else if (reader.ValueTextEquals("computed"u8))
            {
                reader.Read();
                computed = ReadBool(ref reader, props);
            }
            else if (reader.ValueTextEquals("descending"u8))
            {
                reader.Read();
                descending = ReadBool(ref reader, props);
            }
            else if (reader.ValueTextEquals("beforeColumn"u8))
            {
                reader.Read();
                beforeColumn = ReadScalarAsString(ref reader, props);
            }
            else if (reader.ValueTextEquals("afterColumn"u8))
            {
                reader.Read();
                afterColumn = ReadScalarAsString(ref reader, props);
            }
            else if (reader.ValueTextEquals("position"u8))
            {
                reader.Read();
                var p = ReadInt64(ref reader, "position", props);
                position = p.HasValue ? checked((int)p.Value) : null;
            }
            else
            {
                reader.Read();
                reader.Skip();
            }
        }

        if (wrappedColumn is not null)
        {
            return wrappedColumn;
        }

        if (string.IsNullOrEmpty(name))
        {
            throw new ChangeLogParseException("Missing required property 'name' in 'column'.", filePath);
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

    private static ConstraintsConfig? ParseConstraints(ref Utf8JsonReader reader, PropertySubstitutor? props)
    {
        if (reader.TokenType == JsonTokenType.Null)
        {
            return null;
        }

        if (reader.TokenType != JsonTokenType.StartObject)
        {
            reader.Skip();
            return null;
        }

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

        while (reader.Read())
        {
            if (reader.TokenType == JsonTokenType.EndObject) break;
            if (reader.TokenType != JsonTokenType.PropertyName) continue;

            if (reader.ValueTextEquals("primaryKey"u8))
            {
                reader.Read();
                primaryKey = ReadBool(ref reader, props);
            }
            else if (reader.ValueTextEquals("nullable"u8))
            {
                reader.Read();
                nullable = ReadBool(ref reader, props);
            }
            else if (reader.ValueTextEquals("unique"u8))
            {
                reader.Read();
                unique = ReadBool(ref reader, props);
            }
            else if (reader.ValueTextEquals("notNullConstraintName"u8))
            {
                reader.Read();
                notNullConstraintName = ReadScalarAsString(ref reader, props);
            }
            else if (reader.ValueTextEquals("primaryKeyName"u8))
            {
                reader.Read();
                primaryKeyName = ReadScalarAsString(ref reader, props);
            }
            else if (reader.ValueTextEquals("primaryKeyTablespace"u8))
            {
                reader.Read();
                primaryKeyTablespace = ReadScalarAsString(ref reader, props);
            }
            else if (reader.ValueTextEquals("uniqueConstraintName"u8))
            {
                reader.Read();
                uniqueConstraintName = ReadScalarAsString(ref reader, props);
            }
            else if (reader.ValueTextEquals("references"u8))
            {
                reader.Read();
                references = ReadScalarAsString(ref reader, props);
            }
            else if (reader.ValueTextEquals("referencedTableCatalogName"u8))
            {
                reader.Read();
                referencedTableCatalogName = ReadScalarAsString(ref reader, props);
            }
            else if (reader.ValueTextEquals("referencedTableSchemaName"u8))
            {
                reader.Read();
                referencedTableSchemaName = ReadScalarAsString(ref reader, props);
            }
            else if (reader.ValueTextEquals("referencedTableName"u8))
            {
                reader.Read();
                referencedTableName = ReadScalarAsString(ref reader, props);
            }
            else if (reader.ValueTextEquals("referencedColumnNames"u8))
            {
                reader.Read();
                referencedColumnNames = ReadScalarAsString(ref reader, props);
            }
            else if (reader.ValueTextEquals("foreignKeyName"u8))
            {
                reader.Read();
                foreignKeyName = ReadScalarAsString(ref reader, props);
            }
            else if (reader.ValueTextEquals("deleteCascade"u8))
            {
                reader.Read();
                deleteCascade = ReadBool(ref reader, props);
            }
            else if (reader.ValueTextEquals("deferrable"u8))
            {
                reader.Read();
                deferrable = ReadBool(ref reader, props);
            }
            else if (reader.ValueTextEquals("initiallyDeferred"u8))
            {
                reader.Read();
                initiallyDeferred = ReadBool(ref reader, props);
            }
            else if (reader.ValueTextEquals("checkConstraint"u8))
            {
                reader.Read();
                checkConstraint = ReadScalarAsString(ref reader, props);
            }
            else if (reader.ValueTextEquals("validateNullable"u8))
            {
                reader.Read();
                validateNullable = ReadBool(ref reader, props);
            }
            else if (reader.ValueTextEquals("validateUnique"u8))
            {
                reader.Read();
                validateUnique = ReadBool(ref reader, props);
            }
            else if (reader.ValueTextEquals("validatePrimaryKey"u8))
            {
                reader.Read();
                validatePrimaryKey = ReadBool(ref reader, props);
            }
            else if (reader.ValueTextEquals("validateForeignKey"u8))
            {
                reader.Read();
                validateForeignKey = ReadBool(ref reader, props);
            }
            else
            {
                reader.Read();
                reader.Skip();
            }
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

    private static void ReadValidCheckSums(ref Utf8JsonReader reader, List<string> target, PropertySubstitutor? props)
    {
        if (reader.TokenType == JsonTokenType.String)
        {
            var text = ReadScalarAsString(ref reader, props);
            if (!string.IsNullOrWhiteSpace(text))
            {
                target.Add(text);
            }
        }
        else if (reader.TokenType == JsonTokenType.StartArray)
        {
            while (reader.Read())
            {
                if (reader.TokenType == JsonTokenType.EndArray) break;
                ReadValidCheckSums(ref reader, target, props);
            }
        }
        else
        {
            reader.Skip();
        }
    }

    private static StructuredNode ReadNode(ref Utf8JsonReader reader)
    {
        switch (reader.TokenType)
        {
            case JsonTokenType.Null:
                return StructuredNode.NullNode;
            case JsonTokenType.True:
                return StructuredNode.TrueNode;
            case JsonTokenType.False:
                return StructuredNode.FalseNode;
            case JsonTokenType.Number:
                return StructuredNode.Number(Encoding.UTF8.GetString(reader.ValueSpan));
            case JsonTokenType.String:
                return StructuredNode.Scalar(reader.GetString() ?? string.Empty);
            case JsonTokenType.StartArray:
            {
                var list = new List<StructuredNode>();
                while (reader.Read())
                {
                    if (reader.TokenType == JsonTokenType.EndArray) break;
                    list.Add(ReadNode(ref reader));
                }

                return StructuredNode.Array(list);
            }
            case JsonTokenType.StartObject:
            {
                var props = new List<KeyValuePair<string, StructuredNode>>();
                while (reader.Read())
                {
                    if (reader.TokenType == JsonTokenType.EndObject) break;
                    if (reader.TokenType == JsonTokenType.PropertyName)
                    {
                        var name = reader.GetString() ?? string.Empty;
                        reader.Read();
                        props.Add(new KeyValuePair<string, StructuredNode>(name, ReadNode(ref reader)));
                    }
                }

                return StructuredNode.Object(props);
            }
            default:
                return StructuredNode.NullNode;
        }
    }

    private static string? ReadScalarAsString(ref Utf8JsonReader reader, PropertySubstitutor? props)
    {
        var raw = reader.TokenType switch
        {
            JsonTokenType.String => reader.GetString(),
            JsonTokenType.Number => Encoding.UTF8.GetString(reader.ValueSpan),
            JsonTokenType.True => "true",
            JsonTokenType.False => "false",
            _ => null
        };

        return props is not null ? props.Substitute(raw) : raw;
    }

    private static bool? ReadBool(ref Utf8JsonReader reader, PropertySubstitutor? props)
    {
        return reader.TokenType switch
        {
            JsonTokenType.True => true,
            JsonTokenType.False => false,
            JsonTokenType.Null => null,
            JsonTokenType.String => StructuredNode.ParseBoolString(props is not null ? props.Substitute(reader.GetString()) : reader.GetString()),
            _ => null
        };
    }

    private static long? ReadInt64(ref Utf8JsonReader reader, string name, PropertySubstitutor? props)
    {
        if (reader.TokenType == JsonTokenType.Null)
        {
            return null;
        }

        if (reader.TokenType == JsonTokenType.Number && props is null && reader.TryGetInt64(out var val))
        {
            return val;
        }

        var text = ReadScalarAsString(ref reader, props);
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        if (long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var result))
        {
            return result;
        }

        throw new ChangeLogParseException($"Invalid integer value '{text}' for property '{name}'.");
    }
}
