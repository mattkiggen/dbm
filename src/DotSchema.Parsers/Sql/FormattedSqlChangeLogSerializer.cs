using System.Text;
using DotSchema.Core.Abstractions;
using DotSchema.Core.Changes;
using DotSchema.Core.Model;
using DotSchema.Core.Preconditions;
using DotSchema.Parsers.Common;

namespace DotSchema.Parsers.Sql;

public sealed class FormattedSqlChangeLogSerializer : IChangeLogSerializer
{
    private static readonly string[] Extensions = [".sql"];

    public string Format => "sql";
    public IReadOnlyList<string> SupportedExtensions => Extensions;

    public string Serialize(DatabaseChangeLog changeLog, IDatabaseDialect? dialect = null)
    {
        ArgumentNullException.ThrowIfNull(changeLog);

        var sb = new StringBuilder();
        sb.AppendLine("--liquibase formatted sql");

        if (!string.IsNullOrWhiteSpace(changeLog.LogicalFilePath))
        {
            sb.Append("--logicalFilePath:").AppendLine(changeLog.LogicalFilePath);
        }

        foreach (var prop in changeLog.Properties)
        {
            if (!string.IsNullOrEmpty(prop.Name))
            {
                sb.Append("--property name:").Append(FormatAttr(prop.Name));
                if (prop.Value is not null)
                {
                    sb.Append(" value:").Append(FormatAttr(prop.Value));
                }

                if (!prop.Global)
                {
                    sb.Append(" global:false");
                }

                sb.AppendLine();
            }
        }

        foreach (var cs in changeLog.ChangeSets)
        {
            sb.AppendLine();
            WriteChangeSetHeader(sb, cs);

            if (!string.IsNullOrEmpty(cs.Comment))
            {
                foreach (var line in cs.Comment.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n'))
                {
                    sb.Append("--comment ").AppendLine(line);
                }
            }

            foreach (var vcs in cs.ValidCheckSums)
            {
                sb.Append("--validCheckSum: ").AppendLine(vcs);
            }

            if (cs.Preconditions is not null)
            {
                WritePreconditions(sb, cs.Preconditions);
            }

            foreach (var change in cs.Changes)
            {
                WriteChange(sb, change, dialect);
            }

            foreach (var rb in cs.Rollbacks)
            {
                WriteRollback(sb, rb, dialect);
            }
        }

        return sb.ToString();
    }

    private static void WriteChangeSetHeader(StringBuilder sb, ChangeSet cs)
    {
        sb.Append("--changeset ").Append(cs.Author).Append(':').Append(cs.Id);

        if (!string.IsNullOrEmpty(cs.LogicalFilePath))
        {
            sb.Append(" logicalFilePath:").Append(FormatAttr(cs.LogicalFilePath));
        }

        if (!string.IsNullOrEmpty(cs.Context))
        {
            sb.Append(" contextFilter:").Append(FormatAttr(cs.Context));
        }

        if (!string.IsNullOrEmpty(cs.Labels))
        {
            sb.Append(" labels:").Append(FormatAttr(cs.Labels));
        }

        if (!string.IsNullOrEmpty(cs.Dbms))
        {
            sb.Append(" dbms:").Append(FormatAttr(cs.Dbms));
        }

        if (cs.RunAlways) sb.Append(" runAlways:true");
        if (cs.RunOnChange) sb.Append(" runOnChange:true");
        if (!cs.FailOnError) sb.Append(" failOnError:false");
        if (!cs.RunInTransaction) sb.Append(" runInTransaction:false");
        if (cs.Ignore) sb.Append(" ignore:true");

        if (cs.OnValidationFail == OnValidationFail.MarkRan)
        {
            sb.Append(" onValidationFail:MARK_RAN");
        }

        if (cs.RunOrder != RunOrder.Default)
        {
            sb.Append(" runOrder:").Append(cs.RunOrder == RunOrder.First ? "first" : "last");
        }

        if (cs.ObjectQuotingStrategy.HasValue)
        {
            sb.Append(" objectQuotingStrategy:").Append(PreconditionModelCodec.FormatQuotingStrategy(cs.ObjectQuotingStrategy.Value));
        }

        if (!string.IsNullOrEmpty(cs.Created))
        {
            sb.Append(" created:").Append(FormatAttr(cs.Created));
        }

        if (!string.IsNullOrEmpty(cs.RunWith))
        {
            sb.Append(" runWith:").Append(FormatAttr(cs.RunWith));
        }

        // Emit SQL execution flags from the first SqlChange when non-default
        var firstSql = cs.Changes.OfType<SqlChange>().FirstOrDefault();
        if (firstSql is not null)
        {
            if (!firstSql.SplitStatements) sb.Append(" splitStatements:false");
            if (firstSql.StripComments) sb.Append(" stripComments:true");
            if (!string.IsNullOrEmpty(firstSql.EndDelimiter))
            {
                sb.Append(" endDelimiter:").Append(FormatAttr(firstSql.EndDelimiter));
            }
        }

        sb.AppendLine();
    }

    private static void WritePreconditions(StringBuilder sb, PreconditionSet set)
    {
        sb.Append("--preconditions");
        if (set.OnFail != PreconditionOnFail.Halt)
        {
            sb.Append(" onFail:").Append(PreconditionModelCodec.FormatOnFail(set.OnFail));
        }

        if (set.OnError != PreconditionOnError.Halt)
        {
            sb.Append(" onError:").Append(PreconditionModelCodec.FormatOnError(set.OnError));
        }

        if (set.OnSqlOutput != PreconditionOnSqlOutput.Ignore)
        {
            sb.Append(" onSqlOutput:").Append(PreconditionModelCodec.FormatOnSqlOutput(set.OnSqlOutput));
        }

        if (!string.IsNullOrEmpty(set.OnFailMessage))
        {
            sb.Append(" onFailMessage:").Append(FormatAttr(set.OnFailMessage));
        }

        if (!string.IsNullOrEmpty(set.OnErrorMessage))
        {
            sb.Append(" onErrorMessage:").Append(FormatAttr(set.OnErrorMessage));
        }

        sb.AppendLine();

        foreach (var p in set.Preconditions)
        {
            WritePrecondition(sb, p);
        }
    }

    private static void WritePrecondition(StringBuilder sb, PreconditionBase p)
    {
        switch (p)
        {
            case SqlCheckPrecondition sc:
                sb.Append("--precondition-sql-check expectedResult:")
                    .Append(FormatAttr(sc.ExpectedResult))
                    .Append(' ')
                    .AppendLine(sc.Sql.Replace('\n', ' '));
                break;
            case TableExistsPrecondition t:
                sb.Append("--precondition-table-exists tableName:").Append(FormatAttr(t.TableName));
                AppendOptional(sb, "schemaName", t.SchemaName);
                AppendOptional(sb, "catalogName", t.CatalogName);
                sb.AppendLine();
                break;
            case ColumnExistsPrecondition c:
                sb.Append("--precondition-column-exists tableName:").Append(FormatAttr(c.TableName))
                    .Append(" columnName:").Append(FormatAttr(c.ColumnName));
                AppendOptional(sb, "schemaName", c.SchemaName);
                AppendOptional(sb, "catalogName", c.CatalogName);
                sb.AppendLine();
                break;
            case IndexExistsPrecondition ix:
                sb.Append("--precondition-index-exists");
                AppendOptional(sb, "indexName", ix.IndexName);
                AppendOptional(sb, "tableName", ix.TableName);
                AppendOptional(sb, "columnNames", ix.ColumnNames);
                AppendOptional(sb, "schemaName", ix.SchemaName);
                AppendOptional(sb, "catalogName", ix.CatalogName);
                sb.AppendLine();
                break;
            case ViewExistsPrecondition v:
                sb.Append("--precondition-view-exists viewName:").Append(FormatAttr(v.ViewName));
                AppendOptional(sb, "schemaName", v.SchemaName);
                AppendOptional(sb, "catalogName", v.CatalogName);
                sb.AppendLine();
                break;
            case ForeignKeyConstraintExistsPrecondition fk:
                sb.Append("--precondition-foreign-key-exists foreignKeyName:").Append(FormatAttr(fk.ForeignKeyName));
                AppendOptional(sb, "foreignKeyTableName", fk.ForeignKeyTableName);
                AppendOptional(sb, "schemaName", fk.SchemaName);
                AppendOptional(sb, "catalogName", fk.CatalogName);
                sb.AppendLine();
                break;
            case PrimaryKeyExistsPrecondition pk:
                sb.Append("--precondition-primary-key-exists");
                AppendOptional(sb, "primaryKeyName", pk.PrimaryKeyName);
                AppendOptional(sb, "tableName", pk.TableName);
                AppendOptional(sb, "schemaName", pk.SchemaName);
                AppendOptional(sb, "catalogName", pk.CatalogName);
                sb.AppendLine();
                break;
            case UniqueConstraintExistsPrecondition uq:
                sb.Append("--precondition-unique-constraint-exists");
                AppendOptional(sb, "constraintName", uq.ConstraintName);
                AppendOptional(sb, "tableName", uq.TableName);
                AppendOptional(sb, "columnNames", uq.ColumnNames);
                AppendOptional(sb, "schemaName", uq.SchemaName);
                AppendOptional(sb, "catalogName", uq.CatalogName);
                sb.AppendLine();
                break;
            case SequenceExistsPrecondition s:
                sb.Append("--precondition-sequence-exists sequenceName:").Append(FormatAttr(s.SequenceName));
                AppendOptional(sb, "schemaName", s.SchemaName);
                AppendOptional(sb, "catalogName", s.CatalogName);
                sb.AppendLine();
                break;
            case RowCountPrecondition rc:
                sb.Append("--precondition-row-count tableName:").Append(FormatAttr(rc.TableName))
                    .Append(" expectedRows:").Append(rc.ExpectedRows);
                AppendOptional(sb, "schemaName", rc.SchemaName);
                AppendOptional(sb, "catalogName", rc.CatalogName);
                sb.AppendLine();
                break;
            case TableIsEmptyPrecondition te:
                sb.Append("--precondition-table-is-empty tableName:").Append(FormatAttr(te.TableName));
                AppendOptional(sb, "schemaName", te.SchemaName);
                AppendOptional(sb, "catalogName", te.CatalogName);
                sb.AppendLine();
                break;
            case DbmsPrecondition d:
                sb.Append("--precondition-dbms type:").AppendLine(FormatAttr(d.Type));
                break;
            case RunningAsPrecondition r:
                sb.Append("--precondition-running-as username:").AppendLine(FormatAttr(r.Username));
                break;
            case ChangeSetExecutedPrecondition cs:
                sb.Append("--precondition-changeset-executed id:").Append(FormatAttr(cs.Id))
                    .Append(" author:").Append(FormatAttr(cs.Author))
                    .Append(" changeLogFile:").AppendLine(FormatAttr(cs.ChangeLogFile));
                break;
            case ChangeLogPropertyDefinedPrecondition cp:
                sb.Append("--precondition-property-defined property:").Append(FormatAttr(cp.Property));
                AppendOptional(sb, "value", cp.Value);
                sb.AppendLine();
                break;
        }
    }

    private static void WriteChange(StringBuilder sb, ChangeBase change, IDatabaseDialect? dialect)
    {
        if (change is SqlChange sqlChange)
        {
            sb.AppendLine(sqlChange.Sql.TrimEnd());
            return;
        }

        if (dialect is not null)
        {
            var statements = dialect.GenerateSql(change, new SqlGenerationContext());
            if (statements.Count > 0)
            {
                foreach (var stmt in statements)
                {
                    sb.Append(stmt.Sql.TrimEnd());
                    if (!stmt.Sql.TrimEnd().EndsWith(';'))
                    {
                        sb.Append(';');
                    }

                    sb.AppendLine();
                }

                return;
            }
        }

        sb.Append("-- Change: ").AppendLine(change.Description);
    }

    private static void WriteRollback(StringBuilder sb, RollbackDefinition rb, IDatabaseDialect? dialect)
    {
        if (rb.IsExplicitEmpty)
        {
            sb.AppendLine("--rollback empty");
            return;
        }

        if (rb.Changes.Count == 1 && rb.Changes[0] is SqlFileChange sf)
        {
            sb.Append("--rollback-sql-file path:").Append(FormatAttr(sf.Path));
            if (sf.RelativeToChangelogFile) sb.Append(" relativeToChangelogFile:true");
            AppendOptional(sb, "encoding", sf.Encoding);
            AppendOptional(sb, "dbms", sf.Dbms);
            if (!sf.SplitStatements) sb.Append(" splitStatements:false");
            if (sf.StripComments) sb.Append(" stripComments:true");
            AppendOptional(sb, "endDelimiter", sf.EndDelimiter);
            sb.AppendLine();
            return;
        }

        if (!string.IsNullOrEmpty(rb.RawSql))
        {
            foreach (var line in rb.RawSql.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n'))
            {
                sb.Append("--rollback ").AppendLine(line);
            }

            return;
        }

        if (rb.Changes.Count > 0 && dialect is not null)
        {
            var ctx = new SqlGenerationContext { IsRollback = true };
            foreach (var c in rb.Changes)
            {
                foreach (var stmt in dialect.GenerateSql(c, ctx))
                {
                    var text = stmt.Sql.TrimEnd();
                    if (!text.EndsWith(';')) text += ";";
                    sb.Append("--rollback ").AppendLine(text);
                }
            }
        }
    }

    private static void AppendOptional(StringBuilder sb, string key, string? value)
    {
        if (!string.IsNullOrEmpty(value))
        {
            sb.Append(' ').Append(key).Append(':').Append(FormatAttr(value));
        }
    }

    private static string FormatAttr(string value)
    {
        if (value.Length == 0 || value.Any(char.IsWhiteSpace) || value.Contains('"'))
        {
            return $"\"{value.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal)}\"";
        }

        return value;
    }
}
