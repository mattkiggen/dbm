using System.Text;
using DotSchema.Core.Abstractions;
using DotSchema.Core.Changes;
using DotSchema.Core.Exceptions;
using DotSchema.Core.Expressions;
using DotSchema.Core.Model;
using DotSchema.Core.Preconditions;
using DotSchema.Parsers.Common;

namespace DotSchema.Parsers.Sql;

public sealed class FormattedSqlChangeLogParser : IChangeLogParser
{
    private static readonly string[] Extensions = [".sql"];

    public IReadOnlyList<string> SupportedExtensions => Extensions;

    public bool CanParse(string filePath)
    {
        var ext = Path.GetExtension(filePath);
        return string.Equals(ext, ".sql", StringComparison.OrdinalIgnoreCase);
    }

    public DatabaseChangeLog Parse(string filePath, string content, PropertySubstitutor? properties = null)
    {
        var normalized = (content ?? string.Empty).Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        if (normalized.Length > 0 && normalized[0] == '\uFEFF')
        {
            normalized = normalized[1..];
        }

        var lines = normalized.Split('\n');
        if (lines.Length == 0 || !IsFormattedSqlHeader(lines[0]))
        {
            throw new ChangeLogParseException(
                "Formatted SQL file must begin with '--liquibase formatted sql'.",
                filePath,
                1);
        }

        string? fileLogicalPath = null;
        var changeLogProperties = new List<PropertyDefinition>();
        var changeSets = new List<ChangeSet>();
        var includes = new List<IncludeDirective>();

        ChangeSetBuilder? current = null;
        var ignoreNextLines = 0;

        for (var i = 1; i < lines.Length; i++)
        {
            var rawLine = lines[i];
            var trimmed = rawLine.TrimStart();

            if (ignoreNextLines > 0)
            {
                ignoreNextLines--;
                continue;
            }

            if (TryMatchDirective(trimmed, "changeset", out var changeSetRest))
            {
                if (current is not null)
                {
                    changeSets.Add(current.Build(filePath, fileLogicalPath));
                }

                current = ParseChangeSetHeader(changeSetRest, filePath, i + 1, properties, out var headerIgnoreLines);
                ignoreNextLines = headerIgnoreLines;
                continue;
            }

            if (current is null)
            {
                if (TryMatchDirective(trimmed, "logicalFilePath", out var lfpRest))
                {
                    fileLogicalPath = Substitute(lfpRest.TrimStart(':').Trim(), properties);
                }
                else if (TryMatchDirective(trimmed, "property", out var propRest))
                {
                    var attrs = ParseAttributes(propRest);
                    changeLogProperties.Add(new PropertyDefinition
                    {
                        Name = GetAttr(attrs, "name", properties),
                        Value = GetAttr(attrs, "value", properties),
                        File = GetAttr(attrs, "file", properties),
                        Dbms = GetAttr(attrs, "dbms", properties),
                        Context = GetAttr(attrs, "context", properties) ?? GetAttr(attrs, "contextFilter", properties),
                        Labels = GetAttr(attrs, "labels", properties),
                        Global = ParseBool(GetAttr(attrs, "global", properties), true)
                    });
                }
                else if (TryMatchDirective(trimmed, "include", out var incRest))
                {
                    var attrs = ParseAttributes(incRest);
                    var incFile = GetAttr(attrs, "file", properties);
                    if (!string.IsNullOrEmpty(incFile))
                    {
                        includes.Add(new IncludeDirective
                        {
                            File = incFile,
                            RelativeToChangelogFile = ParseBool(GetAttr(attrs, "relativeToChangelogFile", properties), false),
                            Context = GetAttr(attrs, "contextFilter", properties) ?? GetAttr(attrs, "context", properties),
                            Labels = GetAttr(attrs, "labels", properties),
                            Dbms = GetAttr(attrs, "dbms", properties),
                            LogicalFilePath = GetAttr(attrs, "logicalFilePath", properties),
                            ErrorIfMissing = ParseBool(GetAttr(attrs, "errorIfMissing", properties), true)
                        });
                    }
                }
                else if (TryMatchDirective(trimmed, "ignoreLines", out var ilRest))
                {
                    if (int.TryParse(ilRest.TrimStart(':').Trim(), out var skip) && skip > 0)
                    {
                        ignoreNextLines = skip;
                    }
                }

                continue;
            }

            // Inside a changeset
            if (TryMatchDirective(trimmed, "comment", out var commentRest))
            {
                var commentText = Substitute(commentRest.TrimStart(':').Trim(), properties) ?? string.Empty;
                current.AppendComment(commentText);
                continue;
            }

            if (TryMatchDirective(trimmed, "validCheckSum", out var vcsRest))
            {
                var vcs = Substitute(vcsRest.TrimStart(':').Trim(), properties);
                if (!string.IsNullOrEmpty(vcs))
                {
                    current.ValidCheckSums.Add(vcs);
                }

                continue;
            }

            if (TryMatchDirective(trimmed, "ignoreLines", out var csIgnoreRest))
            {
                if (int.TryParse(csIgnoreRest.TrimStart(':').Trim(), out var skip) && skip > 0)
                {
                    ignoreNextLines = skip;
                }

                continue;
            }

            if (TryMatchDirective(trimmed, "preconditions", out var preHeaderRest))
            {
                current.EnsurePreconditionSet(ParseAttributes(preHeaderRest), properties);
                continue;
            }

            if (TryMatchPreconditionDirective(trimmed, out var preName, out var preBody))
            {
                current.EnsurePreconditionSet(null, properties);
                var precondition = ParsePreconditionDirective(preName, preBody, filePath, i + 1, properties);
                current.Preconditions.Add(precondition);
                continue;
            }

            if (TryMatchDirective(trimmed, "rollback-sql-file", out var rbFileRest) ||
                TryMatchDirective(trimmed, "rollbackSqlFile", out rbFileRest))
            {
                current.Rollbacks.Add(ParseRollbackSqlFile(rbFileRest, filePath, i + 1, properties));
                continue;
            }

            if (TryMatchDirective(trimmed, "rollback", out var rbRest))
            {
                current.AppendRollbackLine(Substitute(rbRest.TrimStart(':').Trim(), properties) ?? string.Empty);
                continue;
            }

            // Regular SQL line
            current.SqlLines.Add(Substitute(rawLine, properties) ?? string.Empty);
        }

        if (current is not null)
        {
            changeSets.Add(current.Build(filePath, fileLogicalPath));
        }

        return new DatabaseChangeLog
        {
            FilePath = filePath,
            PhysicalFilePath = filePath,
            LogicalFilePath = fileLogicalPath,
            Properties = changeLogProperties,
            Includes = includes,
            ChangeSets = changeSets
        };
    }

    private static bool IsFormattedSqlHeader(string firstLine)
    {
        var trimmed = firstLine.Trim();
        if (!trimmed.StartsWith("--", StringComparison.Ordinal))
        {
            return false;
        }

        var rest = trimmed[2..].Trim();
        return rest.StartsWith("liquibase formatted sql", StringComparison.OrdinalIgnoreCase);
    }

    private static ChangeSetBuilder ParseChangeSetHeader(
        string rest,
        string filePath,
        int lineNo,
        PropertySubstitutor? props,
        out int ignoreLines)
    {
        ignoreLines = 0;
        var tokens = Tokenize(rest.Trim());
        if (tokens.Count == 0)
        {
            throw new ChangeLogParseException("Invalid --changeset directive: missing 'author:id'.", filePath, lineNo);
        }

        var authorId = tokens[0];
        var colonIdx = authorId.IndexOf(':');
        if (colonIdx <= 0 || colonIdx == authorId.Length - 1)
        {
            throw new ChangeLogParseException(
                $"Invalid --changeset identifier '{authorId}'. Expected 'author:id'.",
                filePath,
                lineNo);
        }

        var author = Substitute(authorId[..colonIdx], props) ?? string.Empty;
        var id = Substitute(authorId[(colonIdx + 1)..], props) ?? string.Empty;

        var attrs = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 1; i < tokens.Count; i++)
        {
            var token = tokens[i];
            var eqColon = token.IndexOf(':');
            if (eqColon > 0)
            {
                var k = token[..eqColon].Trim();
                var v = Unquote(token[(eqColon + 1)..].Trim());
                attrs[k] = v;
            }
        }

        var ignoreLinesText = GetAttr(attrs, "ignoreLines", props);
        if (!string.IsNullOrEmpty(ignoreLinesText) && int.TryParse(ignoreLinesText, out var parsedIgnore) && parsedIgnore > 0)
        {
            ignoreLines = parsedIgnore;
        }

        var oqsText = GetAttr(attrs, "objectQuotingStrategy", props);
        ObjectQuotingStrategy? oqs = string.IsNullOrWhiteSpace(oqsText)
            ? null
            : ExecTypeExtensions.ParseObjectQuotingStrategy(oqsText);

        return new ChangeSetBuilder
        {
            Id = id,
            Author = author,
            LogicalFilePath = GetAttr(attrs, "logicalFilePath", props),
            Context = GetAttr(attrs, "contextFilter", props) ?? GetAttr(attrs, "context", props),
            Labels = GetAttr(attrs, "labels", props),
            Dbms = GetAttr(attrs, "dbms", props),
            RunAlways = ParseBool(GetAttr(attrs, "runAlways", props), false),
            RunOnChange = ParseBool(GetAttr(attrs, "runOnChange", props), false),
            FailOnError = ParseBool(GetAttr(attrs, "failOnError", props), true),
            RunInTransaction = ParseBool(GetAttr(attrs, "runInTransaction", props), true),
            Ignore = ParseBool(GetAttr(attrs, "ignore", props), false),
            OnValidationFail = ChangeModelMapper.ParseOnValidationFail(GetAttr(attrs, "onValidationFail", props)),
            RunOrder = ChangeModelMapper.ParseRunOrder(GetAttr(attrs, "runOrder", props)),
            ObjectQuotingStrategy = oqs,
            Created = GetAttr(attrs, "created", props),
            RunWith = GetAttr(attrs, "runWith", props),
            SplitStatements = ParseBool(GetAttr(attrs, "splitStatements", props), true),
            StripComments = ParseBool(GetAttr(attrs, "stripComments", props), false),
            EndDelimiter = GetAttr(attrs, "endDelimiter", props)
        };
    }

    private static RollbackDefinition ParseRollbackSqlFile(
        string rest,
        string filePath,
        int lineNo,
        PropertySubstitutor? props)
    {
        var attrs = ParseAttributes(rest);
        var path = GetAttr(attrs, "path", props) ?? GetAttr(attrs, "file", props);
        if (string.IsNullOrEmpty(path))
        {
            throw new ChangeLogParseException("Missing 'path' attribute on --rollback-sql-file directive.", filePath, lineNo);
        }

        return new RollbackDefinition
        {
            Changes =
            [
                new SqlFileChange
                {
                    Path = path,
                    RelativeToChangelogFile = ParseBool(GetAttr(attrs, "relativeToChangelogFile", props), false),
                    Encoding = GetAttr(attrs, "encoding", props),
                    Dbms = GetAttr(attrs, "dbms", props),
                    SplitStatements = ParseBool(GetAttr(attrs, "splitStatements", props), true),
                    StripComments = ParseBool(GetAttr(attrs, "stripComments", props), false),
                    EndDelimiter = GetAttr(attrs, "endDelimiter", props)
                }
            ]
        };
    }

    private static PreconditionBase ParsePreconditionDirective(
        string directiveName,
        string body,
        string filePath,
        int lineNo,
        PropertySubstitutor? props)
    {
        var normalized = directiveName.ToLowerInvariant().Replace("-", "", StringComparison.Ordinal);

        if (normalized == "sqlcheck")
        {
            var tokens = TokenizeWithRest(body.Trim(), out var remainder);
            string expectedResult = "1";
            var sql = body.Trim();

            if (tokens.Length > 0 && tokens[0].StartsWith("expectedResult:", StringComparison.OrdinalIgnoreCase))
            {
                expectedResult = Substitute(Unquote(tokens[0]["expectedResult:".Length..]), props) ?? string.Empty;
                sql = Substitute(remainder.Trim(), props) ?? string.Empty;
            }
            else
            {
                var attrs = ParseAttributes(body);
                var exp = GetAttr(attrs, "expectedResult", props);
                if (exp is not null)
                {
                    expectedResult = exp;
                }
            }

            return new SqlCheckPrecondition
            {
                ExpectedResult = expectedResult,
                Sql = sql
            };
        }

        var dAttrs = ParseAttributes(body);
        return normalized switch
        {
            "dbms" => new DbmsPrecondition { Type = RequireAttr(dAttrs, "type", directiveName, filePath, lineNo, props) },
            "runningas" => new RunningAsPrecondition { Username = RequireAttr(dAttrs, "username", directiveName, filePath, lineNo, props) },
            "changesetexecuted" => new ChangeSetExecutedPrecondition
            {
                Id = RequireAttr(dAttrs, "id", directiveName, filePath, lineNo, props),
                Author = RequireAttr(dAttrs, "author", directiveName, filePath, lineNo, props),
                ChangeLogFile = RequireAttr(dAttrs, "changeLogFile", directiveName, filePath, lineNo, props)
            },
            "changelogpropertydefined" or "propertydefined" => new ChangeLogPropertyDefinedPrecondition
            {
                Property = RequireAttr(dAttrs, "property", directiveName, filePath, lineNo, props),
                Value = GetAttr(dAttrs, "value", props)
            },
            "tableexists" => new TableExistsPrecondition
            {
                CatalogName = GetAttr(dAttrs, "catalogName", props),
                SchemaName = GetAttr(dAttrs, "schemaName", props),
                TableName = RequireAttr(dAttrs, "tableName", directiveName, filePath, lineNo, props)
            },
            "columnexists" => new ColumnExistsPrecondition
            {
                CatalogName = GetAttr(dAttrs, "catalogName", props),
                SchemaName = GetAttr(dAttrs, "schemaName", props),
                TableName = RequireAttr(dAttrs, "tableName", directiveName, filePath, lineNo, props),
                ColumnName = RequireAttr(dAttrs, "columnName", directiveName, filePath, lineNo, props)
            },
            "indexexists" => new IndexExistsPrecondition
            {
                CatalogName = GetAttr(dAttrs, "catalogName", props),
                SchemaName = GetAttr(dAttrs, "schemaName", props),
                TableName = GetAttr(dAttrs, "tableName", props),
                IndexName = GetAttr(dAttrs, "indexName", props),
                ColumnNames = GetAttr(dAttrs, "columnNames", props)
            },
            "viewexists" => new ViewExistsPrecondition
            {
                CatalogName = GetAttr(dAttrs, "catalogName", props),
                SchemaName = GetAttr(dAttrs, "schemaName", props),
                ViewName = RequireAttr(dAttrs, "viewName", directiveName, filePath, lineNo, props)
            },
            "foreignkeyexists" or "foreignkeyconstraintexists" => new ForeignKeyConstraintExistsPrecondition
            {
                CatalogName = GetAttr(dAttrs, "catalogName", props),
                SchemaName = GetAttr(dAttrs, "schemaName", props),
                ForeignKeyTableName = GetAttr(dAttrs, "foreignKeyTableName", props),
                ForeignKeyName = RequireAttr(dAttrs, "foreignKeyName", directiveName, filePath, lineNo, props)
            },
            "primarykeyexists" => new PrimaryKeyExistsPrecondition
            {
                CatalogName = GetAttr(dAttrs, "catalogName", props),
                SchemaName = GetAttr(dAttrs, "schemaName", props),
                TableName = GetAttr(dAttrs, "tableName", props),
                PrimaryKeyName = GetAttr(dAttrs, "primaryKeyName", props)
            },
            "uniqueconstraintexists" => new UniqueConstraintExistsPrecondition
            {
                CatalogName = GetAttr(dAttrs, "catalogName", props),
                SchemaName = GetAttr(dAttrs, "schemaName", props),
                TableName = GetAttr(dAttrs, "tableName", props),
                ConstraintName = GetAttr(dAttrs, "constraintName", props),
                ColumnNames = GetAttr(dAttrs, "columnNames", props)
            },
            "sequenceexists" => new SequenceExistsPrecondition
            {
                CatalogName = GetAttr(dAttrs, "catalogName", props),
                SchemaName = GetAttr(dAttrs, "schemaName", props),
                SequenceName = RequireAttr(dAttrs, "sequenceName", directiveName, filePath, lineNo, props)
            },
            "rowcount" => new RowCountPrecondition
            {
                CatalogName = GetAttr(dAttrs, "catalogName", props),
                SchemaName = GetAttr(dAttrs, "schemaName", props),
                TableName = RequireAttr(dAttrs, "tableName", directiveName, filePath, lineNo, props),
                ExpectedRows = long.TryParse(GetAttr(dAttrs, "expectedRows", props), out var er) ? er : 0
            },
            "tableisempty" => new TableIsEmptyPrecondition
            {
                CatalogName = GetAttr(dAttrs, "catalogName", props),
                SchemaName = GetAttr(dAttrs, "schemaName", props),
                TableName = RequireAttr(dAttrs, "tableName", directiveName, filePath, lineNo, props)
            },
            _ => throw new ChangeLogParseException($"Unknown formatted SQL precondition directive '--precondition-{directiveName}'.", filePath, lineNo)
        };
    }

    private static bool TryMatchDirective(string trimmedLine, string directive, out string rest)
    {
        rest = string.Empty;
        if (!trimmedLine.StartsWith("--", StringComparison.Ordinal))
        {
            return false;
        }

        var afterDashes = trimmedLine[2..].TrimStart();
        if (!afterDashes.StartsWith(directive, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (afterDashes.Length == directive.Length)
        {
            rest = string.Empty;
            return true;
        }

        var next = afterDashes[directive.Length];
        if (char.IsWhiteSpace(next) || next == ':')
        {
            rest = afterDashes[directive.Length..];
            return true;
        }

        return false;
    }

    private static bool TryMatchPreconditionDirective(string trimmedLine, out string preconditionName, out string body)
    {
        preconditionName = string.Empty;
        body = string.Empty;
        if (!trimmedLine.StartsWith("--", StringComparison.Ordinal))
        {
            return false;
        }

        var afterDashes = trimmedLine[2..].TrimStart();
        const string prefix = "precondition-";
        if (!afterDashes.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var rest = afterDashes[prefix.Length..];
        var sep = 0;
        while (sep < rest.Length && !char.IsWhiteSpace(rest[sep]) && rest[sep] != ':')
        {
            sep++;
        }

        if (sep == 0)
        {
            return false;
        }

        preconditionName = rest[..sep];
        body = sep < rest.Length ? rest[sep..].TrimStart(':', ' ', '\t') : string.Empty;
        return true;
    }

    private static Dictionary<string, string> ParseAttributes(string text)
    {
        var attrs = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var token in Tokenize(text))
        {
            var colonIdx = token.IndexOf(':');
            if (colonIdx > 0)
            {
                var k = token[..colonIdx].Trim();
                var v = Unquote(token[(colonIdx + 1)..].Trim());
                attrs[k] = v;
            }
        }

        return attrs;
    }

    private static List<string> Tokenize(string input)
    {
        var tokens = new List<string>();
        var i = 0;
        while (i < input.Length)
        {
            while (i < input.Length && char.IsWhiteSpace(input[i])) i++;
            if (i >= input.Length) break;

            var sb = new StringBuilder();
            var inDouble = false;
            var inSingle = false;

            while (i < input.Length)
            {
                var c = input[i];
                if (inDouble)
                {
                    if (c == '\\' && i + 1 < input.Length)
                    {
                        sb.Append(input[i + 1]);
                        i += 2;
                        continue;
                    }

                    if (c == '"') inDouble = false;
                    sb.Append(c);
                    i++;
                }
                else if (inSingle)
                {
                    if (c == '\'') inSingle = false;
                    sb.Append(c);
                    i++;
                }
                else if (c == '"')
                {
                    inDouble = true;
                    sb.Append(c);
                    i++;
                }
                else if (c == '\'')
                {
                    inSingle = true;
                    sb.Append(c);
                    i++;
                }
                else if (char.IsWhiteSpace(c))
                {
                    break;
                }
                else
                {
                    sb.Append(c);
                    i++;
                }
            }

            if (sb.Length > 0)
            {
                tokens.Add(sb.ToString());
            }
        }

        return tokens;
    }

    private static string[] TokenizeWithRest(string input, out string rest)
    {
        var i = 0;
        while (i < input.Length && char.IsWhiteSpace(input[i])) i++;
        if (i >= input.Length)
        {
            rest = string.Empty;
            return [];
        }

        var sb = new StringBuilder();
        var inDouble = false;
        var inSingle = false;
        while (i < input.Length)
        {
            var c = input[i];
            if (inDouble)
            {
                if (c == '"') inDouble = false;
                sb.Append(c);
                i++;
            }
            else if (inSingle)
            {
                if (c == '\'') inSingle = false;
                sb.Append(c);
                i++;
            }
            else if (c == '"')
            {
                inDouble = true;
                sb.Append(c);
                i++;
            }
            else if (c == '\'')
            {
                inSingle = true;
                sb.Append(c);
                i++;
            }
            else if (char.IsWhiteSpace(c))
            {
                break;
            }
            else
            {
                sb.Append(c);
                i++;
            }
        }

        rest = i < input.Length ? input[i..] : string.Empty;
        return [sb.ToString()];
    }

    private static string Unquote(string value)
    {
        if (value.Length >= 2 &&
            ((value[0] == '"' && value[^1] == '"') || (value[0] == '\'' && value[^1] == '\'')))
        {
            return value[1..^1];
        }

        return value;
    }

    private static string? GetAttr(Dictionary<string, string> attrs, string name, PropertySubstitutor? props) =>
        attrs.TryGetValue(name, out var val) ? Substitute(val, props) : null;

    private static string RequireAttr(Dictionary<string, string> attrs, string name, string directive, string filePath, int lineNo, PropertySubstitutor? props) =>
        GetAttr(attrs, name, props)
        ?? throw new ChangeLogParseException($"Missing required attribute '{name}' in '--precondition-{directive}'.", filePath, lineNo);

    private static bool ParseBool(string? value, bool defaultValue) =>
        StructuredNode.ParseBoolString(value) ?? defaultValue;

    private static string? Substitute(string? value, PropertySubstitutor? props) =>
        props is not null ? props.Substitute(value) : value;

    private sealed class ChangeSetBuilder
    {
        public required string Id { get; init; }
        public required string Author { get; init; }
        public string? LogicalFilePath { get; init; }
        public string? Context { get; init; }
        public string? Labels { get; init; }
        public string? Dbms { get; init; }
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
        public bool SplitStatements { get; init; } = true;
        public bool StripComments { get; init; }
        public string? EndDelimiter { get; init; }

        public List<string> ValidCheckSums { get; } = [];
        public List<PreconditionBase> Preconditions { get; } = [];
        public List<string> SqlLines { get; } = [];
        public List<RollbackDefinition> Rollbacks { get; } = [];

        private readonly List<string> _comments = [];
        private readonly List<string> _rollbackLines = [];
        private bool _hasPreconditionSet;
        private PreconditionOnFail _onFail = PreconditionOnFail.Halt;
        private PreconditionOnError _onError = PreconditionOnError.Halt;
        private PreconditionOnSqlOutput _onSqlOutput = PreconditionOnSqlOutput.Ignore;
        private string? _onFailMessage;
        private string? _onErrorMessage;
        private bool _hasRollbackDirective;
        private bool _rollbackExplicitEmpty;

        public void AppendComment(string text)
        {
            if (text.Length > 0)
            {
                _comments.Add(text);
            }
        }

        public void AppendRollbackLine(string line)
        {
            _hasRollbackDirective = true;
            if (line.Length == 0 || line.Equals("empty", StringComparison.OrdinalIgnoreCase))
            {
                if (_rollbackLines.Count == 0)
                {
                    _rollbackExplicitEmpty = true;
                }

                return;
            }

            _rollbackExplicitEmpty = false;
            _rollbackLines.Add(line);
        }

        public void EnsurePreconditionSet(Dictionary<string, string>? attrs, PropertySubstitutor? props)
        {
            _hasPreconditionSet = true;
            if (attrs is null)
            {
                return;
            }

            if (attrs.TryGetValue("onFail", out var onFail))
            {
                _onFail = PreconditionActionParser.ParseOnFail(Substitute(onFail, props));
            }

            if (attrs.TryGetValue("onError", out var onError))
            {
                _onError = PreconditionActionParser.ParseOnError(Substitute(onError, props));
            }

            if (attrs.TryGetValue("onSqlOutput", out var onSqlOutput))
            {
                _onSqlOutput = PreconditionActionParser.ParseOnSqlOutput(Substitute(onSqlOutput, props));
            }

            if (attrs.TryGetValue("onFailMessage", out var onFailMsg))
            {
                _onFailMessage = Substitute(onFailMsg, props);
            }

            if (attrs.TryGetValue("onErrorMessage", out var onErrorMsg))
            {
                _onErrorMessage = Substitute(onErrorMsg, props);
            }
        }

        public ChangeSet Build(string filePath, string? fileLogicalPath)
        {
            var sqlText = string.Join('\n', SqlLines).Trim();
            var changes = new List<ChangeBase>();
            if (sqlText.Length > 0)
            {
                changes.Add(new SqlChange
                {
                    Sql = sqlText,
                    Dbms = Dbms,
                    SplitStatements = SplitStatements,
                    StripComments = StripComments,
                    EndDelimiter = EndDelimiter
                });
            }

            var rollbacks = new List<RollbackDefinition>(Rollbacks);
            if (_hasRollbackDirective)
            {
                if (_rollbackLines.Count > 0)
                {
                    rollbacks.Add(new RollbackDefinition
                    {
                        RawSql = string.Join('\n', _rollbackLines),
                        SplitStatements = SplitStatements,
                        StripComments = !StripComments ? false : true,
                        EndDelimiter = EndDelimiter
                    });
                }
                else if (_rollbackExplicitEmpty || rollbacks.Count == 0)
                {
                    rollbacks.Add(new RollbackDefinition { IsExplicitEmpty = true });
                }
            }

            PreconditionSet? preSet = _hasPreconditionSet
                ? new PreconditionSet
                {
                    OnFail = _onFail,
                    OnError = _onError,
                    OnSqlOutput = _onSqlOutput,
                    OnFailMessage = _onFailMessage,
                    OnErrorMessage = _onErrorMessage,
                    Preconditions = Preconditions
                }
                : null;

            return new ChangeSet
            {
                Id = Id,
                Author = Author,
                FilePath = filePath,
                PhysicalFilePath = filePath,
                LogicalFilePath = LogicalFilePath ?? fileLogicalPath,
                Context = Context,
                Labels = Labels,
                Dbms = Dbms,
                Comment = _comments.Count > 0 ? string.Join('\n', _comments) : null,
                RunAlways = RunAlways,
                RunOnChange = RunOnChange,
                FailOnError = FailOnError,
                RunInTransaction = RunInTransaction,
                Ignore = Ignore,
                OnValidationFail = OnValidationFail,
                RunOrder = RunOrder,
                ObjectQuotingStrategy = ObjectQuotingStrategy,
                Created = Created,
                RunWith = RunWith,
                ValidCheckSums = ValidCheckSums,
                Preconditions = preSet,
                Changes = changes,
                Rollbacks = rollbacks
            };
        }
    }
}
