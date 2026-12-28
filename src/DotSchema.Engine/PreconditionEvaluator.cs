using System.Globalization;
using DotSchema.Core.Abstractions;
using DotSchema.Core.Exceptions;
using DotSchema.Core.Expressions;
using DotSchema.Core.Model;
using DotSchema.Core.Preconditions;

namespace DotSchema.Engine;

public enum PreconditionDisposition
{
    Proceed,
    Skip,
    MarkRan
}

public sealed record PreconditionOutcome(
    PreconditionDisposition Disposition,
    string? Warning = null);

public sealed record PreconditionEvaluationContext
{
    public required IDatabaseConnection Connection { get; init; }
    public required IDatabaseDialect Dialect { get; init; }
    public required ISchemaIntrospector Introspector { get; init; }
    public required IReadOnlyList<RanChangeSet> RanChangeSets { get; init; }
    public IReadOnlyDictionary<string, RanChangeSet>? RanChangeSetsByKey { get; init; }
    public required DotSchemaConfiguration Config { get; init; }
    public PropertySubstitutor? Properties { get; init; }
    public CustomExtensionRegistry? CustomExtensions { get; init; }
    public ObjectQuotingStrategy QuotingStrategy { get; init; } = ObjectQuotingStrategy.Legacy;
    public bool IsSqlOutputMode { get; init; }
}

/// <summary>
/// Evaluates all 20 <see cref="PreconditionBase"/> types plus nested boolean logic and
/// <c>onFail</c>/<c>onError</c>/<c>onSqlOutput</c> actions.
/// </summary>
public sealed class PreconditionEvaluator
{
    private sealed record SingleResult(bool Passed, string? PreconditionName, string? Message);

    public async Task<PreconditionOutcome> EvaluateAsync(
        PreconditionSet? preconditionSet,
        PreconditionEvaluationContext context,
        CancellationToken ct = default)
    {
        if (preconditionSet is null || preconditionSet.Preconditions.Count == 0)
        {
            return new PreconditionOutcome(PreconditionDisposition.Proceed);
        }

        if (context.IsSqlOutputMode)
        {
            switch (preconditionSet.OnSqlOutput)
            {
                case PreconditionOnSqlOutput.Ignore:
                    return new PreconditionOutcome(
                        PreconditionDisposition.Proceed,
                        "Precondition skipped during SQL output generation (onSqlOutput=IGNORE).");
                case PreconditionOnSqlOutput.Fail:
                    throw new PreconditionFailedException(
                        "Precondition failed due to onSqlOutput='FAIL'.",
                        "onSqlOutput",
                        preconditionSet.OnFailMessage);
                case PreconditionOnSqlOutput.Test:
                    break;
            }
        }

        try
        {
            foreach (var precondition in preconditionSet.Preconditions)
            {
                ct.ThrowIfCancellationRequested();
                var result = await EvaluateSingleAsync(precondition, context, ct);
                if (!result.Passed)
                {
                    return HandleFailure(preconditionSet, result);
                }
            }

            return new PreconditionOutcome(PreconditionDisposition.Proceed);
        }
        catch (PreconditionFailedException)
        {
            throw;
        }
        catch (PreconditionErrorException)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return HandleError(preconditionSet, ex);
        }
    }

    private async Task<SingleResult> EvaluateSingleAsync(
        PreconditionBase precondition,
        PreconditionEvaluationContext ctx,
        CancellationToken ct)
    {
        var defaultSchema = ctx.Config.DefaultSchemaName ?? ctx.Dialect.DefaultSchemaName;

        switch (precondition)
        {
            case AndPrecondition and:
                foreach (var child in and.Preconditions)
                {
                    var r = await EvaluateSingleAsync(child, ctx, ct);
                    if (!r.Passed)
                    {
                        return new SingleResult(false, r.PreconditionName ?? and.Name, r.Message);
                    }
                }

                return new SingleResult(true, and.Name, null);

            case OrPrecondition or:
                if (or.Preconditions.Count == 0)
                {
                    return new SingleResult(false, or.Name, "Empty 'or' precondition evaluated to false.");
                }

                var failures = new List<string>();
                foreach (var child in or.Preconditions)
                {
                    var r = await EvaluateSingleAsync(child, ctx, ct);
                    if (r.Passed)
                    {
                        return new SingleResult(true, or.Name, null);
                    }

                    if (r.Message is not null)
                    {
                        failures.Add(r.Message);
                    }
                }

                return new SingleResult(false, or.Name, $"None of the 'or' preconditions passed: {string.Join("; ", failures)}");

            case NotPrecondition not:
                if (not.Preconditions.Count == 0)
                {
                    return new SingleResult(true, not.Name, null);
                }

                var allPassed = true;
                foreach (var child in not.Preconditions)
                {
                    var r = await EvaluateSingleAsync(child, ctx, ct);
                    if (!r.Passed)
                    {
                        allPassed = false;
                        break;
                    }
                }

                return allPassed
                    ? new SingleResult(false, not.Name, "Negated precondition unexpectedly passed.")
                    : new SingleResult(true, not.Name, null);

            case DbmsPrecondition dbms:
            {
                var type = Sub(dbms.Type, ctx);
                var matched = DbmsMatcher.Matches(type, ctx.Dialect.Name);
                return matched
                    ? new SingleResult(true, dbms.Name, null)
                    : new SingleResult(false, dbms.Name, $"DBMS expected '{type}' but was '{ctx.Dialect.Name}'.");
            }

            case RunningAsPrecondition runningAs:
            {
                var expectedUser = Sub(runningAs.Username, ctx);
                var query = ctx.Dialect.GetCurrentUserQuery();
                var actualRaw = await ctx.Connection.ExecuteScalarAsync(query, ct: ct);
                var actualUser = Convert.ToString(actualRaw, CultureInfo.InvariantCulture)?.Trim() ?? string.Empty;
                var matched = string.Equals(actualUser, expectedUser, StringComparison.OrdinalIgnoreCase);
                return matched
                    ? new SingleResult(true, runningAs.Name, null)
                    : new SingleResult(false, runningAs.Name, $"Running as '{actualUser}', expected '{expectedUser}'.");
            }

            case ChangeSetExecutedPrecondition csExec:
            {
                var id = Sub(csExec.Id, ctx);
                var author = Sub(csExec.Author, ctx);
                var file = Sub(csExec.ChangeLogFile, ctx);
                bool found;
                if (ctx.RanChangeSetsByKey is not null)
                {
                    found = ctx.RanChangeSetsByKey.TryGetValue($"{file}::{id}::{author}", out var ran) &&
                            string.Equals(ran.Id, id, StringComparison.Ordinal) &&
                            string.Equals(ran.Author, author, StringComparison.Ordinal);
                }
                else
                {
                    found = false;
                    for (var i = 0; i < ctx.RanChangeSets.Count; i++)
                    {
                        var r = ctx.RanChangeSets[i];
                        if (string.Equals(r.Id, id, StringComparison.Ordinal) &&
                            string.Equals(r.Author, author, StringComparison.Ordinal) &&
                            string.Equals(r.FileName, file, StringComparison.OrdinalIgnoreCase))
                        {
                            found = true;
                            break;
                        }
                    }
                }

                return found
                    ? new SingleResult(true, csExec.Name, null)
                    : new SingleResult(false, csExec.Name, $"ChangeSet '{file}::{id}::{author}' has not been executed.");
            }

            case ChangeLogPropertyDefinedPrecondition prop:
            {
                var key = Sub(prop.Property, ctx);
                var expectedVal = prop.Value is null ? null : Sub(prop.Value, ctx);
                var defined = ctx.Properties?.IsDefined(key, expectedVal) ?? false;
                return defined
                    ? new SingleResult(true, prop.Name, null)
                    : new SingleResult(false, prop.Name, expectedVal is null
                        ? $"ChangeLog property '{key}' is not defined."
                        : $"ChangeLog property '{key}' does not equal '{expectedVal}'.");
            }

            case TableExistsPrecondition tbl:
            {
                var schema = SubOpt(tbl.SchemaName, ctx) ?? defaultSchema;
                var tableName = Sub(tbl.TableName, ctx);
                var exists = await ctx.Introspector.TableExistsAsync(ctx.Connection, schema, tableName, ct);
                return exists
                    ? new SingleResult(true, tbl.Name, null)
                    : new SingleResult(false, tbl.Name, $"Table '{tableName}' does not exist.");
            }

            case ColumnExistsPrecondition col:
            {
                var schema = SubOpt(col.SchemaName, ctx) ?? defaultSchema;
                var tableName = Sub(col.TableName, ctx);
                var columnName = Sub(col.ColumnName, ctx);
                var exists = await ctx.Introspector.ColumnExistsAsync(ctx.Connection, schema, tableName, columnName, ct);
                return exists
                    ? new SingleResult(true, col.Name, null)
                    : new SingleResult(false, col.Name, $"Column '{tableName}.{columnName}' does not exist.");
            }

            case IndexExistsPrecondition idx:
            {
                var schema = SubOpt(idx.SchemaName, ctx) ?? defaultSchema;
                var tableName = SubOpt(idx.TableName, ctx);
                var indexName = SubOpt(idx.IndexName, ctx);
                var columnNames = SubOpt(idx.ColumnNames, ctx);
                var exists = await ctx.Introspector.IndexExistsAsync(ctx.Connection, schema, tableName, indexName, columnNames, ct);
                return exists
                    ? new SingleResult(true, idx.Name, null)
                    : new SingleResult(false, idx.Name, $"Index '{indexName ?? columnNames}' does not exist.");
            }

            case ViewExistsPrecondition view:
            {
                var schema = SubOpt(view.SchemaName, ctx) ?? defaultSchema;
                var viewName = Sub(view.ViewName, ctx);
                var exists = await ctx.Introspector.ViewExistsAsync(ctx.Connection, schema, viewName, ct);
                return exists
                    ? new SingleResult(true, view.Name, null)
                    : new SingleResult(false, view.Name, $"View '{viewName}' does not exist.");
            }

            case ForeignKeyConstraintExistsPrecondition fk:
            {
                var schema = SubOpt(fk.SchemaName, ctx) ?? defaultSchema;
                var tableName = SubOpt(fk.ForeignKeyTableName, ctx);
                var fkName = Sub(fk.ForeignKeyName, ctx);
                var exists = await ctx.Introspector.ForeignKeyExistsAsync(ctx.Connection, schema, tableName, fkName, ct);
                return exists
                    ? new SingleResult(true, fk.Name, null)
                    : new SingleResult(false, fk.Name, $"Foreign key '{fkName}' does not exist.");
            }

            case PrimaryKeyExistsPrecondition pk:
            {
                var schema = SubOpt(pk.SchemaName, ctx) ?? defaultSchema;
                var tableName = SubOpt(pk.TableName, ctx);
                var pkName = SubOpt(pk.PrimaryKeyName, ctx);
                var exists = await ctx.Introspector.PrimaryKeyExistsAsync(ctx.Connection, schema, tableName, pkName, ct);
                return exists
                    ? new SingleResult(true, pk.Name, null)
                    : new SingleResult(false, pk.Name, $"Primary key '{pkName ?? tableName}' does not exist.");
            }

            case UniqueConstraintExistsPrecondition uq:
            {
                var schema = SubOpt(uq.SchemaName, ctx) ?? defaultSchema;
                var tableName = SubOpt(uq.TableName, ctx);
                var constraintName = SubOpt(uq.ConstraintName, ctx);
                var columnNames = SubOpt(uq.ColumnNames, ctx);
                var exists = await ctx.Introspector.UniqueConstraintExistsAsync(ctx.Connection, schema, tableName, constraintName, columnNames, ct);
                return exists
                    ? new SingleResult(true, uq.Name, null)
                    : new SingleResult(false, uq.Name, $"Unique constraint '{constraintName ?? columnNames}' does not exist.");
            }

            case SequenceExistsPrecondition seq:
            {
                var schema = SubOpt(seq.SchemaName, ctx) ?? defaultSchema;
                var seqName = Sub(seq.SequenceName, ctx);
                var exists = await ctx.Introspector.SequenceExistsAsync(ctx.Connection, schema, seqName, ct);
                return exists
                    ? new SingleResult(true, seq.Name, null)
                    : new SingleResult(false, seq.Name, $"Sequence '{seqName}' does not exist.");
            }

            case RowCountPrecondition rc:
            {
                var schema = SubOpt(rc.SchemaName, ctx) ?? ctx.Config.DefaultSchemaName;
                var tableName = Sub(rc.TableName, ctx);
                var formattedTable = ctx.Dialect.FormatTableName(rc.CatalogName ?? ctx.Config.DefaultCatalogName, schema, tableName, ctx.QuotingStrategy);
                var countRaw = await ctx.Connection.ExecuteScalarAsync($"SELECT COUNT(*) FROM {formattedTable}", ct: ct);
                var actualRows = ToInt64(countRaw);
                return actualRows == rc.ExpectedRows
                    ? new SingleResult(true, rc.Name, null)
                    : new SingleResult(false, rc.Name, $"Table '{tableName}' row count was {actualRows}, expected {rc.ExpectedRows}.");
            }

            case TableIsEmptyPrecondition empty:
            {
                var schema = SubOpt(empty.SchemaName, ctx) ?? ctx.Config.DefaultSchemaName;
                var tableName = Sub(empty.TableName, ctx);
                var formattedTable = ctx.Dialect.FormatTableName(empty.CatalogName ?? ctx.Config.DefaultCatalogName, schema, tableName, ctx.QuotingStrategy);
                var countRaw = await ctx.Connection.ExecuteScalarAsync($"SELECT COUNT(*) FROM {formattedTable}", ct: ct);
                var actualRows = ToInt64(countRaw);
                return actualRows == 0
                    ? new SingleResult(true, empty.Name, null)
                    : new SingleResult(false, empty.Name, $"Table '{tableName}' is not empty ({actualRows} rows).");
            }

            case SqlCheckPrecondition sqlCheck:
            {
                var sql = Sub(sqlCheck.Sql, ctx);
                var expected = Sub(sqlCheck.ExpectedResult, ctx);
                var actualRaw = await ctx.Connection.ExecuteScalarAsync(sql, ct: ct);
                var actual = actualRaw is null || actualRaw == DBNull.Value
                    ? "NULL"
                    : Convert.ToString(actualRaw, CultureInfo.InvariantCulture) ?? string.Empty;
                var matched = string.Equals(actual.Trim(), expected.Trim(), StringComparison.OrdinalIgnoreCase);
                return matched
                    ? new SingleResult(true, sqlCheck.Name, null)
                    : new SingleResult(false, sqlCheck.Name, $"SQL check returned '{actual}', expected '{expected}'.");
            }

            case ExpectedQuotingStrategyPrecondition qs:
            {
                var matched = ctx.QuotingStrategy == qs.Strategy;
                return matched
                    ? new SingleResult(true, qs.Name, null)
                    : new SingleResult(false, qs.Name, $"Expected quoting strategy '{qs.Strategy}' but was '{ctx.QuotingStrategy}'.");
            }

            case CustomPrecondition custom:
            {
                if (ctx.CustomExtensions is null || !ctx.CustomExtensions.TryGetPrecondition(custom.ClassName, out var impl) || impl is null)
                {
                    throw new ConfigurationException($"Custom precondition '{custom.ClassName}' is not registered in CustomExtensionRegistry.");
                }

                var resolvedParams = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (var kvp in custom.Params)
                {
                    resolvedParams[kvp.Key] = Sub(kvp.Value, ctx);
                }

                var result = await impl.CheckAsync(resolvedParams, ctx.Connection, ctx.Dialect, ct);
                return new SingleResult(result.Passed, custom.Name, result.Message ?? (result.Passed ? null : $"Custom precondition '{custom.ClassName}' failed."));
            }

            default:
                throw new DotSchemaException($"Unsupported precondition type '{precondition.Name}'.");
        }
    }

    private static PreconditionOutcome HandleFailure(PreconditionSet set, SingleResult failure)
    {
        var message = string.IsNullOrWhiteSpace(set.OnFailMessage)
            ? failure.Message ?? $"Precondition '{failure.PreconditionName}' failed."
            : set.OnFailMessage;

        return set.OnFail switch
        {
            PreconditionOnFail.Continue => new PreconditionOutcome(PreconditionDisposition.Skip, message),
            PreconditionOnFail.MarkRan => new PreconditionOutcome(PreconditionDisposition.MarkRan, message),
            PreconditionOnFail.Warn => new PreconditionOutcome(PreconditionDisposition.Proceed, $"WARN: {message}"),
            _ => throw new PreconditionFailedException(message, failure.PreconditionName, set.OnFailMessage)
        };
    }

    private static PreconditionOutcome HandleError(PreconditionSet set, Exception ex)
    {
        var message = string.IsNullOrWhiteSpace(set.OnErrorMessage)
            ? $"Precondition error: {ex.Message}"
            : set.OnErrorMessage;

        return set.OnError switch
        {
            PreconditionOnError.Continue => new PreconditionOutcome(PreconditionDisposition.Skip, message),
            PreconditionOnError.MarkRan => new PreconditionOutcome(PreconditionDisposition.MarkRan, message),
            PreconditionOnError.Warn => new PreconditionOutcome(PreconditionDisposition.Proceed, $"WARN: {message}"),
            _ => throw new PreconditionErrorException(message, null, set.OnErrorMessage, ex)
        };
    }

    private static string Sub(string value, PreconditionEvaluationContext ctx) =>
        ctx.Properties is null ? value : ctx.Properties.SubstituteRequired(value);

    private static string? SubOpt(string? value, PreconditionEvaluationContext ctx) =>
        value is null ? null : (ctx.Properties is null ? value : ctx.Properties.Substitute(value));

    private static long ToInt64(object? value)
    {
        if (value is null || value == DBNull.Value)
        {
            return 0;
        }

        return value switch
        {
            long l => l,
            int i => i,
            short s => s,
            byte b => b,
            decimal d => (long)d,
            double dbl => (long)dbl,
            _ => long.TryParse(Convert.ToString(value, CultureInfo.InvariantCulture), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed)
                ? parsed
                : 0
        };
    }
}
