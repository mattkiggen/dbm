using System.Text;
using System.Text.Json;
using DotSchema.Core.Abstractions;
using DotSchema.Core.Serialization;
using DotSchema.Core.Snapshot;

namespace DotSchema.Cli;

internal static class OutputFormatter
{
    public static bool IsJsonFormat(string? format) =>
        string.Equals(format?.Trim(), "json", StringComparison.OrdinalIgnoreCase);

    public static string FormatUpdateResult(UpdateResult result, string? format)
    {
        if (IsJsonFormat(format))
        {
            return JsonSerializer.Serialize(result, DotSchemaJsonContext.Default.UpdateResult);
        }

        var sb = new StringBuilder();
        var status = result.Success ? "succeeded" : "failed";
        sb.AppendLine($"Update {status} in {result.DurationMs} ms.");
        if (!string.IsNullOrEmpty(result.DeploymentId))
        {
            sb.AppendLine($"Deployment ID: {result.DeploymentId}");
        }
        sb.AppendLine($"Executed: {result.ExecutedChangeSets.Count}, Skipped: {result.SkippedChangeSets.Count}");
        AppendChangeSetList(sb, "Executed changesets:", result.ExecutedChangeSets);
        AppendChangeSetList(sb, "Skipped changesets:", result.SkippedChangeSets);
        AppendWarnings(sb, result.Warnings);
        return sb.ToString();
    }

    public static string FormatRollbackResult(RollbackResult result, string? format)
    {
        if (IsJsonFormat(format))
        {
            return JsonSerializer.Serialize(result, DotSchemaJsonContext.Default.RollbackResult);
        }

        var sb = new StringBuilder();
        var status = result.Success ? "succeeded" : "failed";
        sb.AppendLine($"Rollback {status} in {result.DurationMs} ms.");
        sb.AppendLine($"Rolled back: {result.RolledBackChangeSets.Count}");
        AppendChangeSetList(sb, "Rolled back changesets:", result.RolledBackChangeSets);
        AppendWarnings(sb, result.Warnings);
        return sb.ToString();
    }

    public static string FormatSqlOutput(SqlOutputResult result, string? format)
    {
        if (IsJsonFormat(format))
        {
            return JsonSerializer.Serialize(result, DotSchemaJsonContext.Default.SqlOutputResult);
        }

        return result.Sql;
    }

    public static string FormatValidationResult(ValidationResult result, string? format)
    {
        if (IsJsonFormat(format))
        {
            return JsonSerializer.Serialize(result, DotSchemaJsonContext.Default.ValidationResult);
        }

        var sb = new StringBuilder();
        sb.AppendLine(result.IsValid ? "Validation passed." : "Validation failed.");
        foreach (var error in result.Errors)
        {
            sb.AppendLine($"  ERROR: {error}");
        }
        AppendWarnings(sb, result.Warnings);
        return sb.ToString();
    }

    public static string FormatStatusResult(StatusResult result, string? format, bool verbose)
    {
        if (IsJsonFormat(format))
        {
            return JsonSerializer.Serialize(result, DotSchemaJsonContext.Default.StatusResult);
        }

        var sb = new StringBuilder();
        if (!string.IsNullOrWhiteSpace(result.Summary))
        {
            sb.AppendLine(result.Summary);
        }
        else
        {
            sb.AppendLine(result.PendingCount == 0
                ? "Database is up to date."
                : $"{result.PendingCount} changeset(s) have not been applied.");
        }

        if (verbose && result.PendingChangeSets.Count > 0)
        {
            AppendChangeSetList(sb, "Pending changesets:", result.PendingChangeSets);
        }
        return sb.ToString();
    }

    public static string FormatUnexpectedChangeSets(UnexpectedChangeSetsResult result, string? format, bool verbose)
    {
        if (IsJsonFormat(format))
        {
            return JsonSerializer.Serialize(result, DotSchemaJsonContext.Default.UnexpectedChangeSetsResult);
        }

        var sb = new StringBuilder();
        sb.AppendLine($"{result.UnexpectedCount} unexpected changeset(s) found.");
        if (verbose && result.UnexpectedChangeSets.Count > 0)
        {
            AppendChangeSetList(sb, "Unexpected changesets:", result.UnexpectedChangeSets);
        }
        return sb.ToString();
    }

    public static string FormatHistory(HistoryResult result, string? format)
    {
        if (IsJsonFormat(format))
        {
            return JsonSerializer.Serialize(result, DotSchemaJsonContext.Default.HistoryResult);
        }

        if (result.Deployments.Count == 0)
        {
            return "No deployments recorded.\n";
        }

        var rows = new List<string[]>(result.Deployments.Count);
        foreach (var d in result.Deployments)
        {
            rows.Add([
                d.OrderExecuted.ToString(),
                d.DeploymentId ?? string.Empty,
                d.DateExecuted.ToString("O"),
                d.Author,
                d.Id,
                d.FileName,
                d.ExecType.ToString(),
                d.Tag ?? string.Empty
            ]);
        }

        return FormatTable(
            ["ORDER", "DEPLOYMENT", "EXECUTED", "AUTHOR", "ID", "FILEPATH", "EXECTYPE", "TAG"],
            rows);
    }

    public static string FormatCalculateChecksum(CalculateChecksumResult result, string? format)
    {
        if (IsJsonFormat(format))
        {
            return JsonSerializer.Serialize(result, DotSchemaJsonContext.Default.CalculateChecksumResult);
        }

        return $"{result.Checksum}\n";
    }

    public static string FormatOperationResult(OperationResult result, string? format)
    {
        if (IsJsonFormat(format))
        {
            return JsonSerializer.Serialize(result, DotSchemaJsonContext.Default.OperationResult);
        }

        return $"{result.Message}\n";
    }

    public static string FormatTagExists(TagExistsResult result, string? format)
    {
        if (IsJsonFormat(format))
        {
            return JsonSerializer.Serialize(result, DotSchemaJsonContext.Default.TagExistsResult);
        }

        return result.Exists
            ? $"The tag '{result.Tag}' already exists in the database.\n"
            : $"The tag '{result.Tag}' does NOT exist in the database.\n";
    }

    public static string FormatLocks(LocksResult result, string? format)
    {
        if (IsJsonFormat(format))
        {
            return JsonSerializer.Serialize(result, DotSchemaJsonContext.Default.LocksResult);
        }

        if (result.Locks.Count == 0)
        {
            return "No changelog locks found.\n";
        }

        var rows = new List<string[]>(result.Locks.Count);
        foreach (var l in result.Locks)
        {
            rows.Add([
                l.Id.ToString(),
                l.Locked ? "true" : "false",
                l.LockGranted?.ToString("O") ?? string.Empty,
                l.LockedBy ?? string.Empty
            ]);
        }

        return FormatTable(["ID", "LOCKED", "LOCK_GRANTED", "LOCKED_BY"], rows);
    }

    public static string FormatExecuteSql(ExecuteSqlResult result, string? format)
    {
        if (IsJsonFormat(format))
        {
            return JsonSerializer.Serialize(result, DotSchemaJsonContext.Default.ExecuteSqlResult);
        }

        var sb = new StringBuilder();
        sb.AppendLine($"Successfully executed {result.StatementsExecuted} statement(s).");
        foreach (var line in result.OutputLines)
        {
            sb.AppendLine(line);
        }
        return sb.ToString();
    }

    public static string FormatSnapshot(SnapshotResult result, string? format)
    {
        if (IsJsonFormat(format))
        {
            return JsonSerializer.Serialize(result.Snapshot, DotSchemaJsonContext.Default.DatabaseSnapshot);
        }

        return string.IsNullOrEmpty(result.FormattedOutput)
            ? JsonSerializer.Serialize(result.Snapshot, DotSchemaJsonContext.Default.DatabaseSnapshot)
            : result.FormattedOutput;
    }

    public static string FormatDiff(DiffResult result, string? format)
    {
        if (IsJsonFormat(format))
        {
            return JsonSerializer.Serialize(result, DotSchemaJsonContext.Default.DiffResult);
        }

        var sb = new StringBuilder();
        sb.AppendLine($"Reference: {result.ReferenceDatabase}");
        sb.AppendLine($"Target:    {result.TargetDatabase}");
        if (result.AreEqual)
        {
            sb.AppendLine("No differences found.");
            return sb.ToString();
        }

        sb.AppendLine($"Differences: {result.Changes.Count}");
        var rows = new List<string[]>(result.Changes.Count);
        foreach (var c in result.Changes)
        {
            rows.Add([
                c.Kind.ToString().ToUpperInvariant(),
                c.ObjectType,
                c.SchemaName ?? string.Empty,
                c.ParentName ?? string.Empty,
                c.ObjectName
            ]);
        }
        sb.Append(FormatTable(["KIND", "TYPE", "SCHEMA", "PARENT", "NAME"], rows));
        return sb.ToString();
    }

    public static string FormatChangeLogGeneration(ChangeLogGenerationResult result, string? format)
    {
        if (IsJsonFormat(format))
        {
            return JsonSerializer.Serialize(result, DotSchemaJsonContext.Default.ChangeLogGenerationResult);
        }

        return $"Generated {result.Format} changelog with {result.ChangeSetCount} changeset(s) at '{result.OutputFile}'.\n";
    }

    public static string FormatDbDoc(DbDocResult result, string? format)
    {
        if (IsJsonFormat(format))
        {
            return JsonSerializer.Serialize(result, DotSchemaJsonContext.Default.DbDocResult);
        }

        var sb = new StringBuilder();
        sb.AppendLine($"Generated {result.GeneratedFiles.Count} documentation file(s) in '{result.OutputDirectory}'.");
        return sb.ToString();
    }

    public static string FormatChecksList(ChecksListResult result, string? format)
    {
        if (IsJsonFormat(format))
        {
            return JsonSerializer.Serialize(result, DotSchemaJsonContext.Default.ChecksListResult);
        }

        if (result.Checks.Count == 0)
        {
            return "No policy checks available.\n";
        }

        var rows = new List<string[]>(result.Checks.Count);
        foreach (var c in result.Checks)
        {
            rows.Add([c.ShortName, c.Severity, c.Scope, c.Description]);
        }
        return FormatTable(["SHORT_NAME", "SEVERITY", "SCOPE", "DESCRIPTION"], rows);
    }

    public static string FormatChecksRun(ChecksRunResult result, string? format)
    {
        if (IsJsonFormat(format))
        {
            return JsonSerializer.Serialize(result, DotSchemaJsonContext.Default.ChecksRunResult);
        }

        var sb = new StringBuilder();
        sb.AppendLine(result.Passed
            ? $"Policy checks passed ({result.TotalChecksExecuted} executed)."
            : $"Policy checks failed ({result.Findings.Count} finding(s), {result.TotalChecksExecuted} executed).");

        if (result.Findings.Count > 0)
        {
            var rows = new List<string[]>(result.Findings.Count);
            foreach (var f in result.Findings)
            {
                rows.Add([f.Severity, f.CheckShortName, f.ChangeSetKey ?? f.ObjectName ?? string.Empty, f.Message]);
            }
            sb.Append(FormatTable(["SEVERITY", "CHECK", "TARGET", "MESSAGE"], rows));
        }
        return sb.ToString();
    }

    public static string FormatFlowResult(FlowResult result, string? format)
    {
        if (IsJsonFormat(format))
        {
            return JsonSerializer.Serialize(result, DotSchemaJsonContext.Default.FlowResult);
        }

        var sb = new StringBuilder();
        sb.AppendLine(result.Success ? "Flow completed successfully." : "Flow failed.");
        if (result.Outcomes.Count > 0)
        {
            var rows = new List<string[]>(result.Outcomes.Count);
            foreach (var o in result.Outcomes)
            {
                rows.Add([o.StageName, o.ActionType, o.Command ?? string.Empty, o.Success ? "OK" : "FAIL", o.Message ?? string.Empty]);
            }
            sb.Append(FormatTable(["STAGE", "ACTION", "COMMAND", "STATUS", "MESSAGE"], rows));
        }
        return sb.ToString();
    }

    private static void AppendChangeSetList(StringBuilder sb, string header, IReadOnlyList<ChangeSetSummary> items)
    {
        if (items.Count == 0)
        {
            return;
        }

        sb.AppendLine(header);
        foreach (var cs in items)
        {
            var exec = cs.ExecType.HasValue ? $" [{cs.ExecType.Value}]" : string.Empty;
            var msg = !string.IsNullOrEmpty(cs.Message) ? $" - {cs.Message}" : string.Empty;
            sb.AppendLine($"  {cs.FilePath}::{cs.Id}::{cs.Author}{exec}{msg}");
        }
    }

    private static void AppendWarnings(StringBuilder sb, IReadOnlyList<string> warnings)
    {
        foreach (var warning in warnings)
        {
            sb.AppendLine($"  WARNING: {warning}");
        }
    }

    internal static string FormatTable(string[] headers, IReadOnlyList<string[]> rows)
    {
        var widths = new int[headers.Length];
        for (var i = 0; i < headers.Length; i++)
        {
            widths[i] = headers[i].Length;
        }

        foreach (var row in rows)
        {
            for (var i = 0; i < headers.Length && i < row.Length; i++)
            {
                if (row[i].Length > widths[i])
                {
                    widths[i] = row[i].Length;
                }
            }
        }

        var sb = new StringBuilder();
        AppendRow(sb, headers, widths);
        for (var i = 0; i < headers.Length; i++)
        {
            if (i > 0) sb.Append("  ");
            sb.Append('-', widths[i]);
        }
        sb.AppendLine();

        foreach (var row in rows)
        {
            AppendRow(sb, row, widths);
        }
        return sb.ToString();
    }

    private static void AppendRow(StringBuilder sb, string[] cells, int[] widths)
    {
        for (var i = 0; i < widths.Length; i++)
        {
            if (i > 0) sb.Append("  ");
            var cell = i < cells.Length ? cells[i] : string.Empty;
            sb.Append(cell);
            if (i < widths.Length - 1 && cell.Length < widths[i])
            {
                sb.Append(' ', widths[i] - cell.Length);
            }
        }
        sb.AppendLine();
    }
}
