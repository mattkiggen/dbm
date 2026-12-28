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
        var span = (content ?? string.Empty).AsSpan();
        var pos = 0;
        if (span.Length > 0 && span[0] == '\uFEFF')
        {
            pos = 1;
        }

        if (!TryReadNextLine(span, ref pos, out var firstLine) || !IsFormattedSqlHeader(firstLine))
        {
            throw new ChangeLogParseException(
                "Formatted SQL file must begin with '--liquibase formatted sql'.",
                filePath,
                1);
        }

        string? fileLogicalPath = null;
        List<PropertyDefinition>? changeLogProperties = null;
        var estimatedChangeSets = Math.Clamp((span.Length - pos) / 256, 4, 500_000);
        var changeSets = new List<ChangeSet>(estimatedChangeSets);
        List<IncludeDirective>? includes = null;

        // Reusable StringBuilders shared across the entire parse
        var sqlBuilder = new StringBuilder(256);
        var commentBuilder = new StringBuilder(64);
        var rollbackBuilder = new StringBuilder(128);

        var current = new ChangeSetBuilder(sqlBuilder, commentBuilder, rollbackBuilder);
        var hasCurrent = false;
        var ignoreNextLines = 0;
        var lineNumber = 1;

        while (TryReadNextLine(span, ref pos, out var rawLine))
        {
            lineNumber++;

            if (ignoreNextLines > 0)
            {
                ignoreNextLines--;
                continue;
            }

            var trimmed = (rawLine.Length > 0 && (rawLine[0] == ' ' || rawLine[0] == '\t')) ? rawLine.TrimStart() : rawLine;

            if (trimmed.Length >= 2 && trimmed[0] == '-' && trimmed[1] == '-')
            {
                var afterDashes = trimmed[2..];
                if (afterDashes.Length > 0 && (afterDashes[0] == ' ' || afterDashes[0] == '\t'))
                {
                    afterDashes = afterDashes.TrimStart();
                }

                if (afterDashes.Length > 0 && (afterDashes[0] | 0x20) == 'c' && TryMatchKeyword(afterDashes, "changeset", out var changeSetRest))
                {
                    if (hasCurrent)
                    {
                        changeSets.Add(current.Build(filePath, fileLogicalPath));
                    }

                    current.Reset();
                    ParseChangeSetHeader(changeSetRest, current, filePath, lineNumber, properties, out var headerIgnoreLines);
                    hasCurrent = true;
                    ignoreNextLines = headerIgnoreLines;
                    continue;
                }

                if (!hasCurrent)
                {
                    if (TryMatchKeyword(afterDashes, "logicalFilePath", out var lfpRest))
                    {
                        fileLogicalPath = Substitute(lfpRest.TrimStart(':').Trim(), properties);
                    }
                    else if (TryMatchKeyword(afterDashes, "property", out var propRest))
                    {
                        var attrs = ParseAttributes(propRest);
                        (changeLogProperties ??= []).Add(new PropertyDefinition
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
                    else if (TryMatchKeyword(afterDashes, "include", out var incRest))
                    {
                        var attrs = ParseAttributes(incRest);
                        var incFile = GetAttr(attrs, "file", properties);
                        if (!string.IsNullOrEmpty(incFile))
                        {
                            (includes ??= []).Add(new IncludeDirective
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
                    else if (TryMatchKeyword(afterDashes, "ignoreLines", out var ilRest))
                    {
                        if (int.TryParse(ilRest.TrimStart(':').Trim(), out var skip) && skip > 0)
                        {
                            ignoreNextLines = skip;
                        }
                    }

                    continue;
                }

                // Inside a changeset: dispatch directive keywords on lowercased first char
                if (afterDashes.Length > 0)
                {
                    switch (afterDashes[0] | 0x20)
                    {
                        case 'c':
                            if (TryMatchKeyword(afterDashes, "comment", out var commentRest))
                            {
                                var commentSpan = commentRest.TrimStart(':').Trim();
                                if (!commentSpan.IsEmpty)
                                {
                                    if (properties is not null)
                                    {
                                        current.AppendComment(properties.Substitute(commentSpan.ToString()) ?? string.Empty);
                                    }
                                    else
                                    {
                                        current.AppendCommentSpan(commentSpan);
                                    }
                                }

                                continue;
                            }

                            break;
                        case 'v':
                            if (TryMatchKeyword(afterDashes, "validCheckSum", out var vcsRest))
                            {
                                var vcs = Substitute(vcsRest.TrimStart(':').Trim(), properties);
                                if (!string.IsNullOrEmpty(vcs))
                                {
                                    current.AddValidCheckSum(vcs);
                                }

                                continue;
                            }

                            break;
                        case 'i':
                            if (TryMatchKeyword(afterDashes, "ignoreLines", out var csIgnoreRest))
                            {
                                if (int.TryParse(csIgnoreRest.TrimStart(':').Trim(), out var skip) && skip > 0)
                                {
                                    ignoreNextLines = skip;
                                }

                                continue;
                            }

                            break;
                        case 'p':
                            if (TryMatchKeyword(afterDashes, "preconditions", out var preHeaderRest))
                            {
                                current.EnsurePreconditionSet(ParseAttributes(preHeaderRest), properties);
                                continue;
                            }

                            if (TryMatchPreconditionKeyword(afterDashes, out var preName, out var preBody))
                            {
                                current.EnsurePreconditionSet(null, properties);
                                var precondition = ParsePreconditionDirective(preName.ToString(), preBody, filePath, lineNumber, properties);
                                current.AddPrecondition(precondition);
                                continue;
                            }

                            break;
                        case 'r':
                            if (TryMatchKeyword(afterDashes, "rollback-sql-file", out var rbFileRest) ||
                                TryMatchKeyword(afterDashes, "rollbackSqlFile", out rbFileRest))
                            {
                                current.AddRollback(ParseRollbackSqlFile(rbFileRest, filePath, lineNumber, properties));
                                continue;
                            }

                            if (TryMatchKeyword(afterDashes, "rollback", out var rbRest))
                            {
                                var rbSpan = rbRest.TrimStart(':').Trim();
                                if (properties is not null)
                                {
                                    current.AppendRollbackLine(properties.Substitute(rbSpan.ToString()) ?? string.Empty);
                                }
                                else
                                {
                                    current.AppendRollbackLineSpan(rbSpan);
                                }

                                continue;
                            }

                            break;
                    }
                }
            }

            if (!hasCurrent)
            {
                continue;
            }

            // Regular SQL line
            if (properties is not null)
            {
                current.AppendSqlLine(properties.Substitute(rawLine.ToString()) ?? string.Empty);
            }
            else
            {
                current.AppendSqlLineSpan(rawLine);
            }
        }

        if (hasCurrent)
        {
            changeSets.Add(current.Build(filePath, fileLogicalPath));
        }

        return new DatabaseChangeLog
        {
            FilePath = filePath,
            PhysicalFilePath = filePath,
            LogicalFilePath = fileLogicalPath,
            Properties = changeLogProperties ?? (IReadOnlyList<PropertyDefinition>)[],
            Includes = includes ?? (IReadOnlyList<IncludeDirective>)[],
            ChangeSets = changeSets
        };
    }

    private static bool TryReadNextLine(ReadOnlySpan<char> content, ref int pos, out ReadOnlySpan<char> line)
    {
        if (pos > content.Length)
        {
            line = default;
            return false;
        }

        // Preserve Split('\n') semantics: trailing newline produces an empty final line, empty content has 1 empty line
        var remaining = content[pos..];
        var nl = remaining.IndexOfAny('\r', '\n');
        if (nl < 0)
        {
            line = remaining;
            pos = content.Length + 1;
            return true;
        }

        line = remaining[..nl];
        pos += nl;
        if (content[pos] == '\r' && pos + 1 < content.Length && content[pos + 1] == '\n')
        {
            pos += 2;
        }
        else
        {
            pos += 1;
        }

        return true;
    }

    private static bool IsFormattedSqlHeader(ReadOnlySpan<char> firstLine)
    {
        var trimmed = firstLine.Trim();
        if (trimmed.Length < 2 || trimmed[0] != '-' || trimmed[1] != '-')
        {
            return false;
        }

        var rest = trimmed[2..].Trim();
        return rest.StartsWith("liquibase formatted sql", StringComparison.OrdinalIgnoreCase);
    }

    private static void ParseChangeSetHeader(
        ReadOnlySpan<char> rest,
        ChangeSetBuilder builder,
        string filePath,
        int lineNo,
        PropertySubstitutor? props,
        out int ignoreLines)
    {
        ignoreLines = 0;
        var span = rest.Trim();
        var cursor = 0;

        if (!TryReadNextToken(span, ref cursor, out var authorIdSpan, out var authorIdOwned))
        {
            throw new ChangeLogParseException("Invalid --changeset directive: missing 'author:id'.", filePath, lineNo);
        }

        var authorId = authorIdOwned.IsEmpty ? authorIdSpan : authorIdOwned;
        var colonIdx = authorId.IndexOf(':');
        if (colonIdx <= 0 || colonIdx == authorId.Length - 1)
        {
            throw new ChangeLogParseException(
                $"Invalid --changeset identifier '{authorId.ToString()}'. Expected 'author:id'.",
                filePath,
                lineNo);
        }

        builder.Author = Substitute(authorId[..colonIdx], props) ?? string.Empty;
        builder.Id = Substitute(authorId[(colonIdx + 1)..], props) ?? string.Empty;

        while (TryReadNextToken(span, ref cursor, out var tokenSpan, out var tokenOwned))
        {
            var token = tokenOwned.IsEmpty ? tokenSpan : tokenOwned;
            var eqColon = token.IndexOf(':');
            if (eqColon <= 0)
            {
                continue;
            }

            var key = token[..eqColon].Trim();
            if (key.IsEmpty)
            {
                continue;
            }

            var val = UnquoteSpan(token[(eqColon + 1)..].Trim());

            switch (key[0] | 0x20)
            {
                case 'c':
                    if (key.Equals("contextFilter", StringComparison.OrdinalIgnoreCase))
                    {
                        builder.Context = Substitute(val, props);
                    }
                    else if (key.Equals("context", StringComparison.OrdinalIgnoreCase))
                    {
                        builder.Context ??= Substitute(val, props);
                    }
                    else if (key.Equals("created", StringComparison.OrdinalIgnoreCase))
                    {
                        builder.Created = Substitute(val, props);
                    }

                    break;
                case 'l':
                    if (key.Equals("labels", StringComparison.OrdinalIgnoreCase))
                    {
                        builder.Labels = Substitute(val, props);
                    }
                    else if (key.Equals("logicalFilePath", StringComparison.OrdinalIgnoreCase))
                    {
                        builder.LogicalFilePath = Substitute(val, props);
                    }

                    break;
                case 'd':
                    if (key.Equals("dbms", StringComparison.OrdinalIgnoreCase))
                    {
                        builder.Dbms = Substitute(val, props);
                    }

                    break;
                case 'r':
                    if (key.Equals("runAlways", StringComparison.OrdinalIgnoreCase))
                    {
                        builder.RunAlways = ParseBoolSpan(val, props, false);
                    }
                    else if (key.Equals("runOnChange", StringComparison.OrdinalIgnoreCase))
                    {
                        builder.RunOnChange = ParseBoolSpan(val, props, false);
                    }
                    else if (key.Equals("runInTransaction", StringComparison.OrdinalIgnoreCase))
                    {
                        builder.RunInTransaction = ParseBoolSpan(val, props, true);
                    }
                    else if (key.Equals("runOrder", StringComparison.OrdinalIgnoreCase))
                    {
                        builder.RunOrder = props is not null
                            ? ChangeModelMapper.ParseRunOrder(Substitute(val, props))
                            : ChangeModelMapper.ParseRunOrderSpan(val);
                    }
                    else if (key.Equals("runWith", StringComparison.OrdinalIgnoreCase))
                    {
                        builder.RunWith = Substitute(val, props);
                    }

                    break;
                case 'f':
                    if (key.Equals("failOnError", StringComparison.OrdinalIgnoreCase))
                    {
                        builder.FailOnError = ParseBoolSpan(val, props, true);
                    }

                    break;
                case 'i':
                    if (key.Equals("ignore", StringComparison.OrdinalIgnoreCase))
                    {
                        builder.Ignore = ParseBoolSpan(val, props, false);
                    }
                    else if (key.Equals("ignoreLines", StringComparison.OrdinalIgnoreCase))
                    {
                        var ilSpan = props is not null ? (props.Substitute(val.ToString()) ?? string.Empty).AsSpan() : val;
                        if (int.TryParse(ilSpan, out var parsedIgnore) && parsedIgnore > 0)
                        {
                            ignoreLines = parsedIgnore;
                        }
                    }

                    break;
                case 'o':
                    if (key.Equals("onValidationFail", StringComparison.OrdinalIgnoreCase))
                    {
                        builder.OnValidationFail = props is not null
                            ? ChangeModelMapper.ParseOnValidationFail(Substitute(val, props))
                            : ChangeModelMapper.ParseOnValidationFailSpan(val);
                    }
                    else if (key.Equals("objectQuotingStrategy", StringComparison.OrdinalIgnoreCase))
                    {
                        var oqsText = Substitute(val, props);
                        builder.ObjectQuotingStrategy = string.IsNullOrWhiteSpace(oqsText)
                            ? null
                            : ExecTypeExtensions.ParseObjectQuotingStrategy(oqsText);
                    }

                    break;
                case 's':
                    if (key.Equals("splitStatements", StringComparison.OrdinalIgnoreCase))
                    {
                        builder.SplitStatements = ParseBoolSpan(val, props, true);
                    }
                    else if (key.Equals("stripComments", StringComparison.OrdinalIgnoreCase))
                    {
                        builder.StripComments = ParseBoolSpan(val, props, false);
                    }

                    break;
                case 'e':
                    if (key.Equals("endDelimiter", StringComparison.OrdinalIgnoreCase))
                    {
                        builder.EndDelimiter = Substitute(val, props);
                    }

                    break;
            }
        }
    }

    private static bool TryReadNextToken(
        ReadOnlySpan<char> input,
        ref int pos,
        out ReadOnlySpan<char> slice,
        out ReadOnlySpan<char> unescaped)
    {
        unescaped = default;
        while (pos < input.Length && char.IsWhiteSpace(input[pos]))
        {
            pos++;
        }

        if (pos >= input.Length)
        {
            slice = default;
            return false;
        }

        var start = pos;
        var inDouble = false;
        var inSingle = false;
        var hasEscape = false;

        while (pos < input.Length)
        {
            var c = input[pos];
            if (inDouble)
            {
                if (c == '\\' && pos + 1 < input.Length)
                {
                    hasEscape = true;
                    pos += 2;
                    continue;
                }

                if (c == '"')
                {
                    inDouble = false;
                }

                pos++;
            }
            else if (inSingle)
            {
                if (c == '\'')
                {
                    inSingle = false;
                }

                pos++;
            }
            else if (c == '"')
            {
                inDouble = true;
                pos++;
            }
            else if (c == '\'')
            {
                inSingle = true;
                pos++;
            }
            else if (char.IsWhiteSpace(c))
            {
                break;
            }
            else
            {
                pos++;
            }
        }

        if (!hasEscape)
        {
            slice = input[start..pos];
            return true;
        }

        // Slow path: unescape backslash sequences inside double quotes
        var sb = new StringBuilder(pos - start);
        inDouble = false;
        inSingle = false;
        for (var i = start; i < pos; i++)
        {
            var c = input[i];
            if (inDouble)
            {
                if (c == '\\' && i + 1 < pos)
                {
                    sb.Append(input[i + 1]);
                    i++;
                    continue;
                }

                if (c == '"')
                {
                    inDouble = false;
                }

                sb.Append(c);
            }
            else if (inSingle)
            {
                if (c == '\'')
                {
                    inSingle = false;
                }

                sb.Append(c);
            }
            else if (c == '"')
            {
                inDouble = true;
                sb.Append(c);
            }
            else if (c == '\'')
            {
                inSingle = true;
                sb.Append(c);
            }
            else
            {
                sb.Append(c);
            }
        }

        slice = default;
        unescaped = sb.ToString().AsSpan();
        return true;
    }

    private static RollbackDefinition ParseRollbackSqlFile(
        ReadOnlySpan<char> rest,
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
        ReadOnlySpan<char> body,
        string filePath,
        int lineNo,
        PropertySubstitutor? props)
    {
        var normalized = directiveName.ToLowerInvariant().Replace("-", "", StringComparison.Ordinal);

        if (normalized == "sqlcheck")
        {
            var trimmedBody = body.Trim();
            var cursor = 0;
            string expectedResult = "1";
            var sql = trimmedBody.ToString();

            if (TryReadNextToken(trimmedBody, ref cursor, out var tokSpan, out var tokOwned))
            {
                var firstToken = tokOwned.IsEmpty ? tokSpan : tokOwned;
                if (firstToken.StartsWith("expectedResult:", StringComparison.OrdinalIgnoreCase))
                {
                    expectedResult = Substitute(UnquoteSpan(firstToken["expectedResult:".Length..]), props) ?? string.Empty;
                    sql = Substitute(trimmedBody[cursor..].Trim(), props) ?? string.Empty;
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

    private static bool TryMatchKeyword(ReadOnlySpan<char> afterDashes, string directive, out ReadOnlySpan<char> rest)
    {
        if (!afterDashes.StartsWith(directive, StringComparison.OrdinalIgnoreCase))
        {
            rest = default;
            return false;
        }

        if (afterDashes.Length == directive.Length)
        {
            rest = default;
            return true;
        }

        var next = afterDashes[directive.Length];
        if (char.IsWhiteSpace(next) || next == ':')
        {
            rest = afterDashes[directive.Length..];
            return true;
        }

        rest = default;
        return false;
    }

    private static bool TryMatchPreconditionKeyword(
        ReadOnlySpan<char> afterDashes,
        out ReadOnlySpan<char> preconditionName,
        out ReadOnlySpan<char> body)
    {
        const string prefix = "precondition-";
        if (!afterDashes.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        {
            preconditionName = default;
            body = default;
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
            preconditionName = default;
            body = default;
            return false;
        }

        preconditionName = rest[..sep];
        body = sep < rest.Length ? rest[sep..].TrimStart(": \t") : default;
        return true;
    }

    private static Dictionary<string, string> ParseAttributes(ReadOnlySpan<char> text)
    {
        var attrs = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var cursor = 0;
        while (TryReadNextToken(text, ref cursor, out var tokSpan, out var tokOwned))
        {
            var token = tokOwned.IsEmpty ? tokSpan : tokOwned;
            var colonIdx = token.IndexOf(':');
            if (colonIdx > 0)
            {
                var k = token[..colonIdx].Trim().ToString();
                var v = UnquoteSpan(token[(colonIdx + 1)..].Trim()).ToString();
                attrs[k] = v;
            }
        }

        return attrs;
    }

    private static ReadOnlySpan<char> UnquoteSpan(ReadOnlySpan<char> value)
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

    private static bool ParseBoolSpan(ReadOnlySpan<char> value, PropertySubstitutor? props, bool defaultValue)
    {
        if (props is not null)
        {
            return StructuredNode.ParseBoolString(props.Substitute(value.ToString())) ?? defaultValue;
        }

        return StructuredNode.ParseBoolSpan(value) ?? defaultValue;
    }

    private static string? Substitute(string? value, PropertySubstitutor? props) =>
        props is not null ? props.Substitute(value) : value;

    private static string Substitute(ReadOnlySpan<char> value, PropertySubstitutor? props) =>
        props is not null ? (props.Substitute(value.ToString()) ?? string.Empty) : value.ToString();

    private sealed class ChangeSetBuilder(StringBuilder sqlBuilder, StringBuilder commentBuilder, StringBuilder rollbackBuilder)
    {
        public string Id = string.Empty;
        public string Author = string.Empty;
        public string? LogicalFilePath;
        public string? Context;
        public string? Labels;
        public string? Dbms;
        public bool RunAlways;
        public bool RunOnChange;
        public bool FailOnError = true;
        public bool RunInTransaction = true;
        public bool Ignore;
        public OnValidationFail OnValidationFail = OnValidationFail.Halt;
        public RunOrder RunOrder = RunOrder.Default;
        public ObjectQuotingStrategy? ObjectQuotingStrategy;
        public string? Created;
        public string? RunWith;
        public bool SplitStatements = true;
        public bool StripComments;
        public string? EndDelimiter;

        private List<string>? _validCheckSums;
        private List<PreconditionBase>? _preconditions;
        private List<RollbackDefinition>? _rollbacks;
        private RollbackDefinition? _singleRollback;
        private bool _hasSqlLine;
        private bool _hasComment;
        private bool _hasRollbackLine;
        private bool _hasPreconditionSet;
        private PreconditionOnFail _onFail = PreconditionOnFail.Halt;
        private PreconditionOnError _onError = PreconditionOnError.Halt;
        private PreconditionOnSqlOutput _onSqlOutput = PreconditionOnSqlOutput.Ignore;
        private string? _onFailMessage;
        private string? _onErrorMessage;
        private bool _hasRollbackDirective;
        private bool _rollbackExplicitEmpty;

        public void Reset()
        {
            Id = string.Empty;
            Author = string.Empty;
            LogicalFilePath = null;
            Context = null;
            Labels = null;
            Dbms = null;
            RunAlways = false;
            RunOnChange = false;
            FailOnError = true;
            RunInTransaction = true;
            Ignore = false;
            OnValidationFail = OnValidationFail.Halt;
            RunOrder = RunOrder.Default;
            ObjectQuotingStrategy = null;
            Created = null;
            RunWith = null;
            SplitStatements = true;
            StripComments = false;
            EndDelimiter = null;

            _validCheckSums = null;
            _preconditions = null;
            _rollbacks = null;
            _singleRollback = null;
            _hasSqlLine = false;
            _hasComment = false;
            _hasRollbackLine = false;
            _hasPreconditionSet = false;
            _onFail = PreconditionOnFail.Halt;
            _onError = PreconditionOnError.Halt;
            _onSqlOutput = PreconditionOnSqlOutput.Ignore;
            _onFailMessage = null;
            _onErrorMessage = null;
            _hasRollbackDirective = false;
            _rollbackExplicitEmpty = false;

            sqlBuilder.Clear();
            commentBuilder.Clear();
            rollbackBuilder.Clear();
        }

        public void AddValidCheckSum(string vcs) => (_validCheckSums ??= []).Add(vcs);

        public void AddPrecondition(PreconditionBase precondition) => (_preconditions ??= []).Add(precondition);

        public void AddRollback(RollbackDefinition rb)
        {
            if (_rollbacks is not null)
            {
                _rollbacks.Add(rb);
            }
            else if (_singleRollback is null)
            {
                _singleRollback = rb;
            }
            else
            {
                _rollbacks = [_singleRollback, rb];
                _singleRollback = null;
            }
        }

        public void AppendSqlLine(string line)
        {
            if (_hasSqlLine)
            {
                sqlBuilder.Append('\n');
            }
            else
            {
                _hasSqlLine = true;
            }

            sqlBuilder.Append(line);
        }

        public void AppendSqlLineSpan(ReadOnlySpan<char> line)
        {
            if (_hasSqlLine)
            {
                sqlBuilder.Append('\n');
            }
            else
            {
                _hasSqlLine = true;
            }

            sqlBuilder.Append(line);
        }

        public void AppendComment(string text)
        {
            if (text.Length > 0)
            {
                if (_hasComment)
                {
                    commentBuilder.Append('\n');
                }
                else
                {
                    _hasComment = true;
                }

                commentBuilder.Append(text);
            }
        }

        public void AppendCommentSpan(ReadOnlySpan<char> text)
        {
            if (!text.IsEmpty)
            {
                if (_hasComment)
                {
                    commentBuilder.Append('\n');
                }
                else
                {
                    _hasComment = true;
                }

                commentBuilder.Append(text);
            }
        }

        public void AppendRollbackLine(string line) => AppendRollbackLineSpan(line.AsSpan());

        public void AppendRollbackLineSpan(ReadOnlySpan<char> line)
        {
            _hasRollbackDirective = true;
            if (line.IsEmpty || line.Equals("empty", StringComparison.OrdinalIgnoreCase))
            {
                if (!_hasRollbackLine)
                {
                    _rollbackExplicitEmpty = true;
                }

                return;
            }

            _rollbackExplicitEmpty = false;
            if (_hasRollbackLine)
            {
                rollbackBuilder.Append('\n');
            }
            else
            {
                _hasRollbackLine = true;
            }

            rollbackBuilder.Append(line);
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
            IReadOnlyList<ChangeBase> changes = [];
            if (_hasSqlLine && sqlBuilder.Length > 0)
            {
                var sqlText = TrimStringBuilder(sqlBuilder);
                if (sqlText.Length > 0)
                {
                    changes =
                    [
                        new SqlChange
                        {
                            Sql = sqlText,
                            Dbms = Dbms,
                            SplitStatements = SplitStatements,
                            StripComments = StripComments,
                            EndDelimiter = EndDelimiter
                        }
                    ];
                }
            }

            if (_hasRollbackDirective)
            {
                if (_hasRollbackLine)
                {
                    AddRollback(new RollbackDefinition
                    {
                        RawSql = rollbackBuilder.ToString(),
                        SplitStatements = SplitStatements,
                        StripComments = StripComments,
                        EndDelimiter = EndDelimiter
                    });
                }
                else if (_rollbackExplicitEmpty || (_singleRollback is null && _rollbacks is null))
                {
                    AddRollback(new RollbackDefinition { IsExplicitEmpty = true });
                }
            }

            IReadOnlyList<RollbackDefinition> rollbacks = _rollbacks is not null
                ? _rollbacks
                : _singleRollback is not null
                    ? [_singleRollback]
                    : [];

            PreconditionSet? preSet = _hasPreconditionSet
                ? new PreconditionSet
                {
                    OnFail = _onFail,
                    OnError = _onError,
                    OnSqlOutput = _onSqlOutput,
                    OnFailMessage = _onFailMessage,
                    OnErrorMessage = _onErrorMessage,
                    Preconditions = _preconditions ?? (IReadOnlyList<PreconditionBase>)[]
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
                Comment = _hasComment ? commentBuilder.ToString() : null,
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
                ValidCheckSums = _validCheckSums ?? (IReadOnlyList<string>)[],
                Preconditions = preSet,
                Changes = changes,
                Rollbacks = rollbacks
            };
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
    }
}
