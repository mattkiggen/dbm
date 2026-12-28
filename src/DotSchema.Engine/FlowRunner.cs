using System.Diagnostics;
using DotSchema.Core.Abstractions;
using DotSchema.Core.Expressions;
using DotSchema.Core.Model;

namespace DotSchema.Engine;

/// <summary>
/// Validates and executes Liquibase-compatible Flow YAML files with stages,
/// conditional <c>if</c> guards, merged args, and guaranteed <c>endStage</c> execution.
/// </summary>
public sealed class FlowRunner
{
    private static readonly HashSet<string> SupportedCommands = new(StringComparer.OrdinalIgnoreCase)
    {
        "update", "update-sql", "update-count", "update-count-sql", "update-to-tag", "update-to-tag-sql",
        "update-testing-rollback", "rollback", "rollback-sql", "rollback-count", "rollback-count-sql",
        "rollback-to-date", "rollback-to-date-sql", "future-rollback-sql", "validate", "status",
        "unexpected-changesets", "history", "clear-checksums", "changelog-sync", "changelog-sync-sql",
        "tag", "tag-exists", "list-locks", "release-locks", "drop-all", "execute-sql", "snapshot",
        "diff", "diff-changelog", "generate-changelog", "db-doc", "checks run", "checks-run",
        "checks show", "checks-show"
    };

    public ValidationResult Validate(FlowFile flow)
    {
        var errors = new List<string>();
        var warnings = new List<string>();

        if (flow.Stages.Count == 0 && flow.EndStage is null)
        {
            errors.Add("Flow file defines no stages.");
        }

        void ValidateStage(FlowStage stage)
        {
            if (string.IsNullOrWhiteSpace(stage.Name))
            {
                errors.Add("Flow stage is missing a name.");
            }

            foreach (var action in stage.Actions)
            {
                if (string.IsNullOrWhiteSpace(action.Type))
                {
                    errors.Add($"Stage '{stage.Name}' contains an action with no type.");
                    continue;
                }

                if (action.Type.Equals("liquibase", StringComparison.OrdinalIgnoreCase) ||
                    action.Type.Equals("dotschema", StringComparison.OrdinalIgnoreCase))
                {
                    if (string.IsNullOrWhiteSpace(action.Command))
                    {
                        errors.Add($"Stage '{stage.Name}' {action.Type} action is missing 'cmd'.");
                    }
                    else if (!SupportedCommands.Contains(action.Command.Trim()))
                    {
                        warnings.Add($"Stage '{stage.Name}' references unrecognized command '{action.Command}'.");
                    }
                }
                else if (!action.Type.Equals("shell", StringComparison.OrdinalIgnoreCase))
                {
                    errors.Add($"Stage '{stage.Name}' has unsupported action type '{action.Type}'.");
                }
            }
        }

        foreach (var stage in flow.Stages)
        {
            ValidateStage(stage);
        }

        if (flow.EndStage is not null)
        {
            ValidateStage(flow.EndStage);
        }

        return new ValidationResult(errors.Count == 0, errors, warnings);
    }

    public async Task<FlowResult> RunAsync(
        FlowFile flow,
        DotSchemaConfiguration baseConfig,
        IDotSchemaService service,
        PropertySubstitutor properties,
        CancellationToken ct = default)
    {
        var outcomes = new List<FlowActionOutcome>();
        var allSucceeded = true;

        async Task RunStageAsync(FlowStage stage)
        {
            foreach (var action in stage.Actions)
            {
                ct.ThrowIfCancellationRequested();

                if (!string.IsNullOrWhiteSpace(action.IfCondition) &&
                    !EvaluateIfCondition(action.IfCondition, properties))
                {
                    outcomes.Add(new FlowActionOutcome(
                        stage.Name,
                        action.Type,
                        action.Command,
                        true,
                        $"Skipped (if='{action.IfCondition}' evaluated to false)."));
                    continue;
                }

                try
                {
                    var outcome = await ExecuteActionAsync(stage.Name, action, flow.GlobalArgs, baseConfig, service, properties, ct);
                    outcomes.Add(outcome);
                    if (!outcome.Success)
                    {
                        allSucceeded = false;
                        return;
                    }
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    allSucceeded = false;
                    outcomes.Add(new FlowActionOutcome(stage.Name, action.Type, action.Command, false, ex.Message));
                    return;
                }
            }
        }

        foreach (var stage in flow.Stages)
        {
            if (!allSucceeded)
            {
                break;
            }

            await RunStageAsync(stage);
        }

        if (flow.EndStage is not null)
        {
            await RunStageAsync(flow.EndStage);
        }

        return new FlowResult(allSucceeded, outcomes);
    }

    public static bool EvaluateIfCondition(string expression, PropertySubstitutor properties)
    {
        var resolved = properties.SubstituteRequired(expression).Trim();
        if (resolved.Length == 0)
        {
            return false;
        }

        // Split by ||
        var orParts = resolved.Split("||", StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (orParts.Length > 1)
        {
            return orParts.Any(p => EvaluateIfCondition(p, properties));
        }

        // Split by &&
        var andParts = resolved.Split("&&", StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (andParts.Length > 1)
        {
            return andParts.All(p => EvaluateIfCondition(p, properties));
        }

        if (resolved.StartsWith('!'))
        {
            return !EvaluateIfCondition(resolved[1..], properties);
        }

        var eqIdx = resolved.IndexOf("==", StringComparison.Ordinal);
        if (eqIdx >= 0)
        {
            var left = Unquote(resolved[..eqIdx].Trim(), properties);
            var right = Unquote(resolved[(eqIdx + 2)..].Trim(), properties);
            return string.Equals(left, right, StringComparison.OrdinalIgnoreCase);
        }

        var neqIdx = resolved.IndexOf("!=", StringComparison.Ordinal);
        if (neqIdx >= 0)
        {
            var left = Unquote(resolved[..neqIdx].Trim(), properties);
            var right = Unquote(resolved[(neqIdx + 2)..].Trim(), properties);
            return !string.Equals(left, right, StringComparison.OrdinalIgnoreCase);
        }

        if (resolved.Equals("true", StringComparison.OrdinalIgnoreCase) || resolved == "1")
        {
            return true;
        }

        if (resolved.Equals("false", StringComparison.OrdinalIgnoreCase) || resolved == "0")
        {
            return false;
        }

        if (properties.TryGetValue(resolved, out var val) && val is not null)
        {
            return !val.Equals("false", StringComparison.OrdinalIgnoreCase) && val != "0" && val.Length > 0;
        }

        return false;
    }

    private static string Unquote(string value, PropertySubstitutor properties)
    {
        var v = value;
        if (v.Length >= 2 && ((v[0] == '"' && v[^1] == '"') || (v[0] == '\'' && v[^1] == '\'')))
        {
            v = v[1..^1];
        }

        return properties.SubstituteRequired(v);
    }

    private static async Task<FlowActionOutcome> ExecuteActionAsync(
        string stageName,
        FlowAction action,
        IReadOnlyDictionary<string, string> flowGlobalArgs,
        DotSchemaConfiguration baseConfig,
        IDotSchemaService service,
        PropertySubstitutor properties,
        CancellationToken ct)
    {
        if (action.Type.Equals("shell", StringComparison.OrdinalIgnoreCase))
        {
            var cmdLine = properties.SubstituteRequired(action.Command ?? string.Empty);
            var psi = OperatingSystem.IsWindows()
                ? new ProcessStartInfo("cmd.exe") { ArgumentList = { "/c", cmdLine } }
                : new ProcessStartInfo("/bin/sh") { ArgumentList = { "-c", cmdLine } };
            psi.UseShellExecute = false;
            psi.RedirectStandardOutput = true;
            psi.RedirectStandardError = true;
            using var proc = Process.Start(psi) ?? throw new InvalidOperationException($"Failed to start shell command '{cmdLine}'.");
            await proc.WaitForExitAsync(ct);
            var outText = (await proc.StandardOutput.ReadToEndAsync(ct)).Trim();
            var errText = (await proc.StandardError.ReadToEndAsync(ct)).Trim();
            return new FlowActionOutcome(
                stageName,
                action.Type,
                action.Command,
                proc.ExitCode == 0,
                proc.ExitCode == 0 ? outText : errText);
        }

        var mergedGlobal = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var kv in flowGlobalArgs) mergedGlobal[kv.Key] = properties.SubstituteRequired(kv.Value);
        foreach (var kv in action.GlobalArgs) mergedGlobal[kv.Key] = properties.SubstituteRequired(kv.Value);

        var cmdArgs = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var kv in action.CmdArgs) cmdArgs[kv.Key] = properties.SubstituteRequired(kv.Value);

        string? Arg(string key, string? fallback = null) =>
            cmdArgs.TryGetValue(key, out var v) ? v :
            mergedGlobal.TryGetValue(key, out var gv) ? gv : fallback;

        var config = baseConfig with
        {
            Url = Arg("url", baseConfig.Url),
            Username = Arg("username", baseConfig.Username),
            Password = Arg("password", baseConfig.Password),
            Dialect = Arg("dialect", baseConfig.Dialect),
            ChangeLogFile = Arg("changelog-file") ?? Arg("changeLogFile") ?? baseConfig.ChangeLogFile,
            Contexts = Arg("context-filter") ?? Arg("contexts") ?? baseConfig.Contexts,
            LabelFilter = Arg("label-filter") ?? Arg("labels") ?? baseConfig.LabelFilter,
            DefaultSchemaName = Arg("default-schema-name") ?? Arg("defaultSchemaName") ?? baseConfig.DefaultSchemaName,
            ReferenceUrl = Arg("reference-url") ?? Arg("referenceUrl") ?? baseConfig.ReferenceUrl,
            ReferenceDialect = Arg("reference-dialect") ?? Arg("referenceDialect") ?? baseConfig.ReferenceDialect
        };

        var cmd = (action.Command ?? string.Empty).Trim().ToLowerInvariant().Replace('_', '-');
        switch (cmd)
        {
            case "update":
            {
                var r = await service.UpdateAsync(new UpdateRequest(config), ct);
                return new FlowActionOutcome(stageName, action.Type, action.Command, r.Success, $"Executed {r.ExecutedChangeSets.Count} changeset(s).");
            }
            case "update-sql":
            {
                var r = await service.UpdateSqlAsync(new UpdateRequest(config), ct);
                return new FlowActionOutcome(stageName, action.Type, action.Command, true, $"Generated SQL for {r.IncludedChangeSets.Count} changeset(s).");
            }
            case "update-count":
            {
                var count = int.Parse(Arg("count") ?? "1", System.Globalization.CultureInfo.InvariantCulture);
                var r = await service.UpdateCountAsync(new UpdateCountRequest(config, count), ct);
                return new FlowActionOutcome(stageName, action.Type, action.Command, r.Success, $"Executed {r.ExecutedChangeSets.Count} changeset(s).");
            }
            case "update-to-tag":
            {
                var tag = Arg("tag") ?? throw new InvalidOperationException("Flow action 'update-to-tag' requires 'tag' arg.");
                var r = await service.UpdateToTagAsync(new UpdateToTagRequest(config, tag), ct);
                return new FlowActionOutcome(stageName, action.Type, action.Command, r.Success, $"Updated to tag '{tag}'.");
            }
            case "update-testing-rollback":
            {
                var r = await service.UpdateTestingRollbackAsync(new UpdateRequest(config), ct);
                return new FlowActionOutcome(stageName, action.Type, action.Command, r.Success, $"Update-testing-rollback completed ({r.ExecutedChangeSets.Count} changesets).");
            }
            case "rollback":
            {
                var tag = Arg("tag") ?? throw new InvalidOperationException("Flow action 'rollback' requires 'tag' arg.");
                var r = await service.RollbackAsync(new RollbackToTagRequest(config, tag), ct);
                return new FlowActionOutcome(stageName, action.Type, action.Command, r.Success, $"Rolled back {r.RolledBackChangeSets.Count} changeset(s).");
            }
            case "rollback-count":
            {
                var count = int.Parse(Arg("count") ?? "1", System.Globalization.CultureInfo.InvariantCulture);
                var r = await service.RollbackCountAsync(new RollbackCountRequest(config, count), ct);
                return new FlowActionOutcome(stageName, action.Type, action.Command, r.Success, $"Rolled back {r.RolledBackChangeSets.Count} changeset(s).");
            }
            case "validate":
            {
                var r = await service.ValidateAsync(config, ct);
                return new FlowActionOutcome(stageName, action.Type, action.Command, r.IsValid, r.IsValid ? "Valid." : string.Join("; ", r.Errors));
            }
            case "status":
            {
                var r = await service.StatusAsync(new StatusRequest(config), ct);
                return new FlowActionOutcome(stageName, action.Type, action.Command, true, r.Summary);
            }
            case "history":
            {
                var r = await service.HistoryAsync(config, ct);
                return new FlowActionOutcome(stageName, action.Type, action.Command, true, $"{r.Deployments.Count} executed changeset(s).");
            }
            case "tag":
            {
                var tag = Arg("tag") ?? throw new InvalidOperationException("Flow action 'tag' requires 'tag' arg.");
                var r = await service.TagAsync(new TagRequest(config, tag), ct);
                return new FlowActionOutcome(stageName, action.Type, action.Command, r.Success, r.Message);
            }
            case "tag-exists":
            {
                var tag = Arg("tag") ?? throw new InvalidOperationException("Flow action 'tag-exists' requires 'tag' arg.");
                var r = await service.TagExistsAsync(new TagRequest(config, tag), ct);
                return new FlowActionOutcome(stageName, action.Type, action.Command, true, r.Exists ? $"Tag '{tag}' exists." : $"Tag '{tag}' does not exist.");
            }
            case "clear-checksums":
            {
                var r = await service.ClearChecksumsAsync(config, ct);
                return new FlowActionOutcome(stageName, action.Type, action.Command, r.Success, r.Message);
            }
            case "changelog-sync":
            {
                var r = await service.ChangeLogSyncAsync(new UpdateRequest(config), ct);
                return new FlowActionOutcome(stageName, action.Type, action.Command, r.Success, $"Synced {r.ExecutedChangeSets.Count} changeset(s).");
            }
            case "list-locks":
            {
                var r = await service.ListLocksAsync(config, ct);
                return new FlowActionOutcome(stageName, action.Type, action.Command, true, $"{r.Locks.Count} lock row(s).");
            }
            case "release-locks":
            {
                var r = await service.ReleaseLocksAsync(config, ct);
                return new FlowActionOutcome(stageName, action.Type, action.Command, r.Success, r.Message);
            }
            case "drop-all":
            {
                var r = await service.DropAllAsync(new DropAllRequest(config, Arg("schemas")), ct);
                return new FlowActionOutcome(stageName, action.Type, action.Command, r.Success, r.Message);
            }
            case "snapshot":
            {
                var r = await service.SnapshotAsync(new SnapshotRequest(config, Arg("format", "json"), Arg("schemas")), ct);
                return new FlowActionOutcome(stageName, action.Type, action.Command, true, $"Captured {r.Snapshot.Schemas.Count} schema(s).");
            }
            case "diff":
            {
                var r = await service.DiffAsync(new DiffRequest(config, Arg("diff-types"), Arg("format", "text")), ct);
                return new FlowActionOutcome(stageName, action.Type, action.Command, true, $"Diff found {r.Changes.Count} difference(s).");
            }
            case "checks run" or "checks-run":
            {
                var r = await service.ChecksRunAsync(new ChecksRunRequest(config, Arg("checks-scope"), Arg("format", "text")), ct);
                return new FlowActionOutcome(stageName, action.Type, action.Command, r.Passed, $"Executed {r.TotalChecksExecuted} check(s), {r.Findings.Count} finding(s).");
            }
            case "checks show" or "checks-show":
            {
                var r = await service.ChecksShowAsync(ct);
                return new FlowActionOutcome(stageName, action.Type, action.Command, true, $"{r.Checks.Count} built-in check(s).");
            }
            case "db-doc":
            {
                var outDir = Arg("output-directory") ?? Arg("outputDirectory") ?? "dbdoc";
                var r = await service.DbDocAsync(new DbDocRequest(config, outDir), ct);
                return new FlowActionOutcome(stageName, action.Type, action.Command, true, $"Generated {r.GeneratedFiles.Count} doc file(s).");
            }
            default:
                return new FlowActionOutcome(stageName, action.Type, action.Command, false, $"Unsupported flow command '{action.Command}'.");
        }
    }
}
