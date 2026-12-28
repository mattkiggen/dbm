using System.Collections.Frozen;
using DotSchema.Core.Exceptions;
using DotSchema.Core.Expressions;
using DotSchema.Core.Model;
using DotSchema.Core.Preconditions;

namespace DotSchema.Parsers.Common;

internal static class PreconditionModelCodec
{
    private enum PreconditionSetKey
    {
        OnFail,
        OnError,
        OnSqlOutput,
        OnFailMessage,
        OnErrorMessage,
        Preconditions
    }

    private static readonly FrozenDictionary<string, PreconditionSetKey> SetKeys =
        new Dictionary<string, PreconditionSetKey>(StringComparer.OrdinalIgnoreCase)
        {
            ["onFail"] = PreconditionSetKey.OnFail,
            ["onError"] = PreconditionSetKey.OnError,
            ["onSqlOutput"] = PreconditionSetKey.OnSqlOutput,
            ["onFailMessage"] = PreconditionSetKey.OnFailMessage,
            ["onErrorMessage"] = PreconditionSetKey.OnErrorMessage,
            ["preconditions"] = PreconditionSetKey.Preconditions
        }.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);

    private static readonly FrozenDictionary<string, Func<string, StructuredNode, string?, PropertySubstitutor?, PreconditionBase>> Parsers =
        new Dictionary<string, Func<string, StructuredNode, string?, PropertySubstitutor?, PreconditionBase>>(StringComparer.OrdinalIgnoreCase)
        {
            ["and"] = static (name, node, filePath, props) => new AndPrecondition { Preconditions = ParseNestedList(node, filePath, props) },
            ["or"] = static (name, node, filePath, props) => new OrPrecondition { Preconditions = ParseNestedList(node, filePath, props) },
            ["not"] = static (name, node, filePath, props) => new NotPrecondition { Preconditions = ParseNestedList(node, filePath, props) },
            ["dbms"] = static (name, node, filePath, props) => new DbmsPrecondition
            {
                Type = node.GetRequiredString("type", name, filePath, props)
            },
            ["runningAs"] = static (name, node, filePath, props) => new RunningAsPrecondition
            {
                Username = node.GetRequiredString("username", name, filePath, props)
            },
            ["changeSetExecuted"] = static (name, node, filePath, props) => new ChangeSetExecutedPrecondition
            {
                Id = node.GetRequiredString("id", name, filePath, props),
                Author = node.GetRequiredString("author", name, filePath, props),
                ChangeLogFile = node.GetRequiredString("changeLogFile", name, filePath, props)
            },
            ["changeLogPropertyDefined"] = static (name, node, filePath, props) => new ChangeLogPropertyDefinedPrecondition
            {
                Property = node.GetRequiredString("property", name, filePath, props),
                Value = node.GetString("value", props)
            },
            ["tableExists"] = static (name, node, filePath, props) => new TableExistsPrecondition
            {
                CatalogName = node.GetString("catalogName", props),
                SchemaName = node.GetString("schemaName", props),
                TableName = node.GetRequiredString("tableName", name, filePath, props)
            },
            ["columnExists"] = static (name, node, filePath, props) => new ColumnExistsPrecondition
            {
                CatalogName = node.GetString("catalogName", props),
                SchemaName = node.GetString("schemaName", props),
                TableName = node.GetRequiredString("tableName", name, filePath, props),
                ColumnName = node.GetRequiredString("columnName", name, filePath, props)
            },
            ["indexExists"] = static (name, node, filePath, props) => new IndexExistsPrecondition
            {
                CatalogName = node.GetString("catalogName", props),
                SchemaName = node.GetString("schemaName", props),
                TableName = node.GetString("tableName", props),
                IndexName = node.GetString("indexName", props),
                ColumnNames = node.GetString("columnNames", props)
            },
            ["viewExists"] = static (name, node, filePath, props) => new ViewExistsPrecondition
            {
                CatalogName = node.GetString("catalogName", props),
                SchemaName = node.GetString("schemaName", props),
                ViewName = node.GetRequiredString("viewName", name, filePath, props)
            },
            ["foreignKeyConstraintExists"] = static (name, node, filePath, props) => new ForeignKeyConstraintExistsPrecondition
            {
                CatalogName = node.GetString("catalogName", props),
                SchemaName = node.GetString("schemaName", props),
                ForeignKeyTableName = node.GetString("foreignKeyTableName", props),
                ForeignKeyName = node.GetRequiredString("foreignKeyName", name, filePath, props)
            },
            ["primaryKeyExists"] = static (name, node, filePath, props) => new PrimaryKeyExistsPrecondition
            {
                CatalogName = node.GetString("catalogName", props),
                SchemaName = node.GetString("schemaName", props),
                TableName = node.GetString("tableName", props),
                PrimaryKeyName = node.GetString("primaryKeyName", props)
            },
            ["uniqueConstraintExists"] = static (name, node, filePath, props) => new UniqueConstraintExistsPrecondition
            {
                CatalogName = node.GetString("catalogName", props),
                SchemaName = node.GetString("schemaName", props),
                TableName = node.GetString("tableName", props),
                ConstraintName = node.GetString("constraintName", props),
                ColumnNames = node.GetString("columnNames", props)
            },
            ["sequenceExists"] = static (name, node, filePath, props) => new SequenceExistsPrecondition
            {
                CatalogName = node.GetString("catalogName", props),
                SchemaName = node.GetString("schemaName", props),
                SequenceName = node.GetRequiredString("sequenceName", name, filePath, props)
            },
            ["rowCount"] = static (name, node, filePath, props) => new RowCountPrecondition
            {
                CatalogName = node.GetString("catalogName", props),
                SchemaName = node.GetString("schemaName", props),
                TableName = node.GetRequiredString("tableName", name, filePath, props),
                ExpectedRows = node.GetInt64("expectedRows", props) ?? 0
            },
            ["tableIsEmpty"] = static (name, node, filePath, props) => new TableIsEmptyPrecondition
            {
                CatalogName = node.GetString("catalogName", props),
                SchemaName = node.GetString("schemaName", props),
                TableName = node.GetRequiredString("tableName", name, filePath, props)
            },
            ["sqlCheck"] = static (name, node, filePath, props) => new SqlCheckPrecondition
            {
                ExpectedResult = node.GetRequiredString("expectedResult", name, filePath, props),
                Sql = node.GetString("sql", props) ?? node.GetString("text", props) ?? string.Empty
            },
            ["expectedQuotingStrategy"] = static (name, node, filePath, props) => new ExpectedQuotingStrategyPrecondition
            {
                Strategy = ExecTypeExtensions.ParseObjectQuotingStrategy(node.GetString("strategy", props))
            },
            ["customPrecondition"] = static (name, node, filePath, props) => new CustomPrecondition
            {
                ClassName = node.GetRequiredString("className", name, filePath, props),
                Params = ParseParams(node.GetProperty("params"), props)
            }
        }.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);

    public static PreconditionSet ParseSet(StructuredNode node, string? filePath, PropertySubstitutor? props)
    {
        var onFail = PreconditionOnFail.Halt;
        var onError = PreconditionOnError.Halt;
        var onSqlOutput = PreconditionOnSqlOutput.Ignore;
        string? onFailMessage = null;
        string? onErrorMessage = null;
        var items = new List<PreconditionBase>();

        if (node.Kind == StructuredNodeKind.Array && node.Items is not null)
        {
            var count = node.Items.Count;
            for (var i = 0; i < count; i++)
            {
                var entry = node.Items[i];
                if (entry.Kind != StructuredNodeKind.Object || entry.Properties is null)
                {
                    continue;
                }

                var propCount = entry.Properties.Count;
                for (var j = 0; j < propCount; j++)
                {
                    var kvp = entry.Properties[j];
                    if (SetKeys.TryGetValue(kvp.Key, out var key))
                    {
                        switch (key)
                        {
                            case PreconditionSetKey.OnFail:
                                onFail = PreconditionActionParser.ParseOnFail(kvp.Value.AsString(props));
                                break;
                            case PreconditionSetKey.OnError:
                                onError = PreconditionActionParser.ParseOnError(kvp.Value.AsString(props));
                                break;
                            case PreconditionSetKey.OnSqlOutput:
                                onSqlOutput = PreconditionActionParser.ParseOnSqlOutput(kvp.Value.AsString(props));
                                break;
                            case PreconditionSetKey.OnFailMessage:
                                onFailMessage = kvp.Value.AsString(props);
                                break;
                            case PreconditionSetKey.OnErrorMessage:
                                onErrorMessage = kvp.Value.AsString(props);
                                break;
                            default:
                                items.Add(ParseOne(kvp.Key, kvp.Value, filePath, props));
                                break;
                        }
                    }
                    else
                    {
                        items.Add(ParseOne(kvp.Key, kvp.Value, filePath, props));
                    }
                }
            }
        }
        else if (node.Kind == StructuredNodeKind.Object && node.Properties is not null)
        {
            var propCount = node.Properties.Count;
            for (var j = 0; j < propCount; j++)
            {
                var kvp = node.Properties[j];
                if (SetKeys.TryGetValue(kvp.Key, out var key))
                {
                    switch (key)
                    {
                        case PreconditionSetKey.OnFail:
                            onFail = PreconditionActionParser.ParseOnFail(kvp.Value.AsString(props));
                            break;
                        case PreconditionSetKey.OnError:
                            onError = PreconditionActionParser.ParseOnError(kvp.Value.AsString(props));
                            break;
                        case PreconditionSetKey.OnSqlOutput:
                            onSqlOutput = PreconditionActionParser.ParseOnSqlOutput(kvp.Value.AsString(props));
                            break;
                        case PreconditionSetKey.OnFailMessage:
                            onFailMessage = kvp.Value.AsString(props);
                            break;
                        case PreconditionSetKey.OnErrorMessage:
                            onErrorMessage = kvp.Value.AsString(props);
                            break;
                        case PreconditionSetKey.Preconditions:
                            if (kvp.Value.Kind == StructuredNodeKind.Array && kvp.Value.Items is not null)
                            {
                                var childCount = kvp.Value.Items.Count;
                                for (var k = 0; k < childCount; k++)
                                {
                                    AddEntriesFromObject(kvp.Value.Items[k], items, filePath, props);
                                }
                            }

                            break;
                    }
                }
                else
                {
                    items.Add(ParseOne(kvp.Key, kvp.Value, filePath, props));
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

    public static PreconditionBase ParseOne(string name, StructuredNode node, string? filePath, PropertySubstitutor? props)
    {
        if (Parsers.TryGetValue(name, out var parser))
        {
            return parser(name, node, filePath, props);
        }

        throw new ChangeLogParseException($"Unknown precondition '{name}'.", filePath, node.LineNumber > 0 ? node.LineNumber : null);
    }

    public static StructuredNode ExportSet(PreconditionSet set)
    {
        var entries = new List<StructuredNode>();

        if (set.OnFail != PreconditionOnFail.Halt)
        {
            entries.Add(SinglePair("onFail", StructuredNode.Scalar(FormatOnFail(set.OnFail))));
        }

        if (set.OnError != PreconditionOnError.Halt)
        {
            entries.Add(SinglePair("onError", StructuredNode.Scalar(FormatOnError(set.OnError))));
        }

        if (set.OnSqlOutput != PreconditionOnSqlOutput.Ignore)
        {
            entries.Add(SinglePair("onSqlOutput", StructuredNode.Scalar(FormatOnSqlOutput(set.OnSqlOutput))));
        }

        if (!string.IsNullOrEmpty(set.OnFailMessage))
        {
            entries.Add(SinglePair("onFailMessage", StructuredNode.Scalar(set.OnFailMessage)));
        }

        if (!string.IsNullOrEmpty(set.OnErrorMessage))
        {
            entries.Add(SinglePair("onErrorMessage", StructuredNode.Scalar(set.OnErrorMessage)));
        }

        foreach (var p in set.Preconditions)
        {
            entries.Add(SinglePair(p.Name, ExportOne(p)));
        }

        return StructuredNode.Array(entries);
    }

    public static StructuredNode ExportOne(PreconditionBase precondition)
    {
        switch (precondition)
        {
            case AndPrecondition and:
                return ExportNested(and.Preconditions);
            case OrPrecondition or:
                return ExportNested(or.Preconditions);
            case NotPrecondition not:
                return ExportNested(not.Preconditions);
            case DbmsPrecondition d:
                return Obj(b => b.Add("type", d.Type));
            case RunningAsPrecondition r:
                return Obj(b => b.Add("username", r.Username));
            case ChangeSetExecutedPrecondition cs:
                return Obj(b =>
                {
                    b.Add("id", cs.Id);
                    b.Add("author", cs.Author);
                    b.Add("changeLogFile", cs.ChangeLogFile);
                });
            case ChangeLogPropertyDefinedPrecondition prop:
                return Obj(b =>
                {
                    b.Add("property", prop.Property);
                    b.Add("value", prop.Value);
                });
            case TableExistsPrecondition t:
                return Obj(b =>
                {
                    b.Add("catalogName", t.CatalogName);
                    b.Add("schemaName", t.SchemaName);
                    b.Add("tableName", t.TableName);
                });
            case ColumnExistsPrecondition c:
                return Obj(b =>
                {
                    b.Add("catalogName", c.CatalogName);
                    b.Add("schemaName", c.SchemaName);
                    b.Add("tableName", c.TableName);
                    b.Add("columnName", c.ColumnName);
                });
            case IndexExistsPrecondition i:
                return Obj(b =>
                {
                    b.Add("catalogName", i.CatalogName);
                    b.Add("schemaName", i.SchemaName);
                    b.Add("tableName", i.TableName);
                    b.Add("indexName", i.IndexName);
                    b.Add("columnNames", i.ColumnNames);
                });
            case ViewExistsPrecondition v:
                return Obj(b =>
                {
                    b.Add("catalogName", v.CatalogName);
                    b.Add("schemaName", v.SchemaName);
                    b.Add("viewName", v.ViewName);
                });
            case ForeignKeyConstraintExistsPrecondition fk:
                return Obj(b =>
                {
                    b.Add("catalogName", fk.CatalogName);
                    b.Add("schemaName", fk.SchemaName);
                    b.Add("foreignKeyTableName", fk.ForeignKeyTableName);
                    b.Add("foreignKeyName", fk.ForeignKeyName);
                });
            case PrimaryKeyExistsPrecondition pk:
                return Obj(b =>
                {
                    b.Add("catalogName", pk.CatalogName);
                    b.Add("schemaName", pk.SchemaName);
                    b.Add("tableName", pk.TableName);
                    b.Add("primaryKeyName", pk.PrimaryKeyName);
                });
            case UniqueConstraintExistsPrecondition uq:
                return Obj(b =>
                {
                    b.Add("catalogName", uq.CatalogName);
                    b.Add("schemaName", uq.SchemaName);
                    b.Add("tableName", uq.TableName);
                    b.Add("constraintName", uq.ConstraintName);
                    b.Add("columnNames", uq.ColumnNames);
                });
            case SequenceExistsPrecondition s:
                return Obj(b =>
                {
                    b.Add("catalogName", s.CatalogName);
                    b.Add("schemaName", s.SchemaName);
                    b.Add("sequenceName", s.SequenceName);
                });
            case RowCountPrecondition rc:
                return Obj(b =>
                {
                    b.Add("catalogName", rc.CatalogName);
                    b.Add("schemaName", rc.SchemaName);
                    b.Add("tableName", rc.TableName);
                    b.Add("expectedRows", rc.ExpectedRows);
                });
            case TableIsEmptyPrecondition te:
                return Obj(b =>
                {
                    b.Add("catalogName", te.CatalogName);
                    b.Add("schemaName", te.SchemaName);
                    b.Add("tableName", te.TableName);
                });
            case SqlCheckPrecondition sc:
                return Obj(b =>
                {
                    b.Add("expectedResult", sc.ExpectedResult);
                    b.Add("sql", sc.Sql);
                });
            case ExpectedQuotingStrategyPrecondition eq:
                return Obj(b => b.Add("strategy", FormatQuotingStrategy(eq.Strategy)));
            case CustomPrecondition cp:
                return Obj(b =>
                {
                    b.Add("className", cp.ClassName);
                    if (cp.Params.Count > 0)
                    {
                        var list = new List<StructuredNode>(cp.Params.Count);
                        foreach (var kvp in cp.Params)
                        {
                            var pb = new ObjectBuilder();
                            pb.Add("name", kvp.Key);
                            pb.Add("value", kvp.Value);
                            list.Add(SinglePair("param", pb.Build()));
                        }

                        b.Add("params", StructuredNode.Array(list));
                    }
                });
            default:
                throw new NotSupportedException($"Unsupported precondition type: '{precondition.Name}'.");
        }
    }

    public static string FormatOnFail(PreconditionOnFail value) => value switch
    {
        PreconditionOnFail.Continue => "CONTINUE",
        PreconditionOnFail.MarkRan => "MARK_RAN",
        PreconditionOnFail.Warn => "WARN",
        _ => "HALT"
    };

    public static string FormatOnError(PreconditionOnError value) => value switch
    {
        PreconditionOnError.Continue => "CONTINUE",
        PreconditionOnError.MarkRan => "MARK_RAN",
        PreconditionOnError.Warn => "WARN",
        _ => "HALT"
    };

    public static string FormatOnSqlOutput(PreconditionOnSqlOutput value) => value switch
    {
        PreconditionOnSqlOutput.Test => "TEST",
        PreconditionOnSqlOutput.Fail => "FAIL",
        _ => "IGNORE"
    };

    public static string FormatQuotingStrategy(ObjectQuotingStrategy strategy) => strategy switch
    {
        ObjectQuotingStrategy.QuoteAllObjects => "QUOTE_ALL_OBJECTS",
        ObjectQuotingStrategy.QuoteOnlyReservedWords => "QUOTE_ONLY_RESERVED_WORDS",
        _ => "LEGACY"
    };

    private static List<PreconditionBase> ParseNestedList(StructuredNode node, string? filePath, PropertySubstitutor? props)
    {
        var items = new List<PreconditionBase>();
        if (node.Kind == StructuredNodeKind.Array && node.Items is not null)
        {
            var count = node.Items.Count;
            for (var i = 0; i < count; i++)
            {
                AddEntriesFromObject(node.Items[i], items, filePath, props);
            }
        }
        else if (node.Kind == StructuredNodeKind.Object && node.Properties is not null)
        {
            AddEntriesFromObject(node, items, filePath, props);
        }

        return items;
    }

    private static void AddEntriesFromObject(StructuredNode obj, List<PreconditionBase> target, string? filePath, PropertySubstitutor? props)
    {
        if (obj.Kind != StructuredNodeKind.Object || obj.Properties is null)
        {
            return;
        }

        var count = obj.Properties.Count;
        for (var i = 0; i < count; i++)
        {
            var kvp = obj.Properties[i];
            if (string.Equals(kvp.Key, "preconditions", StringComparison.OrdinalIgnoreCase) && kvp.Value.Kind == StructuredNodeKind.Array)
            {
                target.AddRange(ParseNestedList(kvp.Value, filePath, props));
                continue;
            }

            target.Add(ParseOne(kvp.Key, kvp.Value, filePath, props));
        }
    }

    internal static Dictionary<string, string> ParseParams(StructuredNode? node, PropertySubstitutor? props)
    {
        var dict = new Dictionary<string, string>(StringComparer.Ordinal);
        if (node is null)
        {
            return dict;
        }

        if (node.Kind == StructuredNodeKind.Array && node.Items is not null)
        {
            var count = node.Items.Count;
            for (var i = 0; i < count; i++)
            {
                var item = node.Items[i];
                var paramObj = item.GetProperty("param") ?? item;
                var name = paramObj.GetString("name", props);
                var value = paramObj.GetString("value", props) ?? string.Empty;
                if (!string.IsNullOrEmpty(name))
                {
                    dict[name] = value;
                }
            }
        }
        else if (node.Kind == StructuredNodeKind.Object && node.Properties is not null)
        {
            var count = node.Properties.Count;
            for (var i = 0; i < count; i++)
            {
                var kvp = node.Properties[i];
                dict[kvp.Key] = kvp.Value.AsString(props) ?? string.Empty;
            }
        }

        return dict;
    }

    private static StructuredNode ExportNested(IReadOnlyList<PreconditionBase> items)
    {
        var list = new List<StructuredNode>(items.Count);
        for (var i = 0; i < items.Count; i++)
        {
            var item = items[i];
            list.Add(SinglePair(item.Name, ExportOne(item)));
        }

        return StructuredNode.Array(list);
    }

    private static StructuredNode SinglePair(string key, StructuredNode value) =>
        StructuredNode.Object([new KeyValuePair<string, StructuredNode>(key, value)]);

    private static StructuredNode Obj(Action<ObjectBuilder> build)
    {
        var b = new ObjectBuilder();
        build(b);
        return b.Build();
    }
}
