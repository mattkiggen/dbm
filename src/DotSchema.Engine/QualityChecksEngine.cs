using System.Collections.Concurrent;
using System.Collections.Frozen;
using System.Text.Json;
using System.Text.RegularExpressions;
using DotSchema.Core.Abstractions;
using DotSchema.Core.Changes;
using DotSchema.Core.Model;
using DotSchema.Core.Snapshot;

namespace DotSchema.Engine;

/// <summary>
/// Built-in Liquibase-compatible policy checks engine supporting configurable
/// <c>--checks-settings-file</c> overrides with zero reflection.
/// </summary>
public sealed partial class QualityChecksEngine
{
    private const int MaxCustomRegexCacheSize = 256;
    private static readonly ConcurrentDictionary<string, Regex> CustomNameRegexCache = new(StringComparer.Ordinal);

    [GeneratedRegex(@"^[a-zA-Z_][a-zA-Z0-9_]*$", RegexOptions.CultureInvariant)]
    private static partial Regex DefaultObjectNameRegex();

    [GeneratedRegex(@"\bTRUNCATE\s+TABLE\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex TruncateTableRegex();

    [GeneratedRegex(@"\bGRANT\s+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SqlGrantRegex();

    [GeneratedRegex(@"\bREVOKE\s+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SqlRevokeRegex();

    [GeneratedRegex(@"\bSELECT\s+\*", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SqlSelectStarRegex();

    [GeneratedRegex(@"\bDROP\s+(SCHEMA|DATABASE)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex DropSchemaRegex();

    private static Regex GetObjectNameRegex(string? pattern)
    {
        if (string.IsNullOrWhiteSpace(pattern))
        {
            return DefaultObjectNameRegex();
        }

        if (CustomNameRegexCache.TryGetValue(pattern, out var cached))
        {
            return cached;
        }

        var compiled = new Regex(pattern, RegexOptions.CultureInvariant, TimeSpan.FromSeconds(2));
        if (CustomNameRegexCache.Count < MaxCustomRegexCacheSize)
        {
            CustomNameRegexCache.TryAdd(pattern, compiled);
        }

        return compiled;
    }
    public sealed class CheckOverride
    {
        public bool? Enabled { get; set; }
        public string? Severity { get; set; }
        public string? Pattern { get; set; }
    }

    private static readonly IReadOnlyList<PolicyCheckDefinition> BuiltInChecks =
    [
        new("ChangeRollbackRequired", "Rollback Required", "WARN", "changelog", "Flags changesets without explicit rollback or auto-rollback support."),
        new("ChangeDropTableWarn", "Drop Table Warning", "WARN", "changelog", "Warns when a changeset drops a table."),
        new("ChangeDropColumnWarn", "Drop Column Warning", "WARN", "changelog", "Warns when a changeset drops a column."),
        new("ChangeTruncateTableWarn", "Truncate Table Warning", "WARN", "changelog", "Warns when raw SQL contains TRUNCATE TABLE."),
        new("SqlGrantWarn", "SQL Grant Warning", "WARN", "changelog", "Warns when raw SQL executes GRANT."),
        new("SqlRevokeWarn", "SQL Revoke Info", "INFO", "changelog", "Flags raw SQL executing REVOKE."),
        new("SqlSelectStarWarn", "SQL SELECT * Warning", "INFO", "changelog", "Flags raw SQL containing SELECT *."),
        new("NoDropSchemaWarn", "Drop Schema/Database Blocked", "CRITICAL", "changelog", "Blocks DROP SCHEMA or DROP DATABASE statements."),
        new("ChangesetCommentCheck", "Changeset Comment Check", "INFO", "changelog", "Flags changesets missing a comment."),
        new("ChangesetContextCheck", "Changeset Context Check", "INFO", "changelog", "Flags changesets missing a context filter."),
        new("ChangesetLabelCheck", "Changeset Label Check", "INFO", "changelog", "Flags changesets missing labels."),
        new("OneChangePerChangeset", "One Change Per Changeset", "INFO", "changelog", "Flags changesets containing multiple changes."),
        new("ObjectNameMustMatch", "Object Name Pattern Check", "WARN", "changelog,database", "Validates table, column, index, and view names against a naming regex."),
        new("TableCreatedWithoutPrimaryKey", "Table Without Primary Key", "WARN", "changelog,database", "Flags tables created without a primary key.")
    ];

    private static readonly FrozenDictionary<string, PolicyCheckDefinition> BuiltInChecksByName =
        BuiltInChecks.ToFrozenDictionary(c => c.ShortName, StringComparer.OrdinalIgnoreCase);

    public ChecksListResult ListChecks() => new(BuiltInChecks);

    public ChecksRunResult Run(
        DatabaseChangeLog? changeLog,
        DatabaseSnapshot? snapshot,
        IAutoRollbackGenerator autoRollbackGenerator,
        string? checksScope = null,
        string? settingsFilePath = null)
    {
        var overrides = LoadOverrides(settingsFilePath);
        var scopeSet = ParseScopes(checksScope);
        var findings = new List<PolicyCheckFinding>();
        var executed = 0;

        bool IsEnabled(string shortName, out string severity, out string? pattern)
        {
            var def = BuiltInChecksByName[shortName];
            severity = def.Severity;
            pattern = null;

            if (overrides.TryGetValue(shortName, out var ov))
            {
                if (ov.Enabled == false)
                {
                    return false;
                }

                if (!string.IsNullOrWhiteSpace(ov.Severity))
                {
                    severity = ov.Severity.Trim().ToUpperInvariant();
                }

                pattern = ov.Pattern;
            }

            return true;
        }

        if (changeLog is not null && (scopeSet.Count == 0 || scopeSet.Contains("changelog")))
        {
            executed += RunChangeLogChecks(changeLog, autoRollbackGenerator, IsEnabled, findings);
        }

        if (snapshot is not null && scopeSet.Contains("database"))
        {
            executed += RunDatabaseChecks(snapshot, IsEnabled, findings);
        }

        var passed = !findings.Any(f => IsBlockingSeverity(f.Severity));
        return new ChecksRunResult(passed, executed, findings);
    }

    private static int RunChangeLogChecks(
        DatabaseChangeLog changeLog,
        IAutoRollbackGenerator autoRollbackGenerator,
        CheckFilter isEnabled,
        List<PolicyCheckFinding> findings)
    {
        var activeChecks = 0;

        bool rollbackOn = isEnabled("ChangeRollbackRequired", out var rollbackSev, out _);
        if (rollbackOn) activeChecks++;

        bool dropTableOn = isEnabled("ChangeDropTableWarn", out var dropTableSev, out _);
        if (dropTableOn) activeChecks++;

        bool dropColumnOn = isEnabled("ChangeDropColumnWarn", out var dropColumnSev, out _);
        if (dropColumnOn) activeChecks++;

        bool truncateOn = isEnabled("ChangeTruncateTableWarn", out var truncateSev, out _);
        if (truncateOn) activeChecks++;

        bool grantOn = isEnabled("SqlGrantWarn", out var grantSev, out _);
        if (grantOn) activeChecks++;

        bool revokeOn = isEnabled("SqlRevokeWarn", out var revokeSev, out _);
        if (revokeOn) activeChecks++;

        bool selectStarOn = isEnabled("SqlSelectStarWarn", out var selectStarSev, out _);
        if (selectStarOn) activeChecks++;

        bool dropSchemaOn = isEnabled("NoDropSchemaWarn", out var dropSchemaSev, out _);
        if (dropSchemaOn) activeChecks++;

        bool commentOn = isEnabled("ChangesetCommentCheck", out var commentSev, out _);
        if (commentOn) activeChecks++;

        bool contextOn = isEnabled("ChangesetContextCheck", out var contextSev, out _);
        if (contextOn) activeChecks++;

        bool labelOn = isEnabled("ChangesetLabelCheck", out var labelSev, out _);
        if (labelOn) activeChecks++;

        bool oneChangeOn = isEnabled("OneChangePerChangeset", out var oneChangeSev, out _);
        if (oneChangeOn) activeChecks++;

        bool namingOn = isEnabled("ObjectNameMustMatch", out var namingSev, out var namingPattern);
        Regex? nameRegex = null;
        if (namingOn)
        {
            activeChecks++;
            nameRegex = GetObjectNameRegex(namingPattern);
        }

        bool noPkOn = isEnabled("TableCreatedWithoutPrimaryKey", out var noPkSev, out _);
        if (noPkOn) activeChecks++;

        foreach (var cs in changeLog.ChangeSets)
        {
            if (commentOn && string.IsNullOrWhiteSpace(cs.Comment))
            {
                findings.Add(new PolicyCheckFinding("ChangesetCommentCheck", commentSev, $"ChangeSet '{cs.Key}' is missing a comment.", cs.Key));
            }

            if (contextOn && string.IsNullOrWhiteSpace(cs.Context))
            {
                findings.Add(new PolicyCheckFinding("ChangesetContextCheck", contextSev, $"ChangeSet '{cs.Key}' has no context filter.", cs.Key));
            }

            if (labelOn && string.IsNullOrWhiteSpace(cs.Labels))
            {
                findings.Add(new PolicyCheckFinding("ChangesetLabelCheck", labelSev, $"ChangeSet '{cs.Key}' has no labels.", cs.Key));
            }

            if (oneChangeOn && cs.Changes.Count > 1)
            {
                findings.Add(new PolicyCheckFinding("OneChangePerChangeset", oneChangeSev, $"ChangeSet '{cs.Key}' contains {cs.Changes.Count} changes (recommended: 1).", cs.Key));
            }

            if (rollbackOn && cs.Rollbacks.Count == 0 && cs.Changes.Count > 0)
            {
                var missingRollback = false;
                for (var i = 0; i < cs.Changes.Count; i++)
                {
                    var c = cs.Changes[i];
                    if (c is not (EmptyChange or TagDatabaseChange or OutputChange) &&
                        !autoRollbackGenerator.SupportsAutoRollback(c))
                    {
                        missingRollback = true;
                        break;
                    }
                }

                if (missingRollback)
                {
                    findings.Add(new PolicyCheckFinding("ChangeRollbackRequired", rollbackSev, $"ChangeSet '{cs.Key}' has no explicit rollback and cannot be auto-rolled back.", cs.Key));
                }
            }

            foreach (var change in cs.Changes)
            {
                if (dropTableOn && change is DropTableChange dt)
                {
                    findings.Add(new PolicyCheckFinding("ChangeDropTableWarn", dropTableSev, $"ChangeSet '{cs.Key}' drops table '{dt.TableName}'.", cs.Key, dt.TableName));
                }

                if (dropColumnOn && change is DropColumnChange dc)
                {
                    findings.Add(new PolicyCheckFinding("ChangeDropColumnWarn", dropColumnSev, $"ChangeSet '{cs.Key}' drops column '{dc.ColumnName ?? "*"}' from '{dc.TableName}'.", cs.Key, dc.TableName));
                }

                if (noPkOn && change is CreateTableChange ct)
                {
                    var hasPk = false;
                    for (var i = 0; i < ct.Columns.Count; i++)
                    {
                        if (ct.Columns[i].Constraints?.PrimaryKey == true)
                        {
                            hasPk = true;
                            break;
                        }
                    }

                    if (!hasPk)
                    {
                        findings.Add(new PolicyCheckFinding("TableCreatedWithoutPrimaryKey", noPkSev, $"Table '{ct.TableName}' is created without a primary key.", cs.Key, ct.TableName));
                    }
                }

                if (nameRegex is not null)
                {
                    CheckChangeObjectNames(change, nameRegex, namingSev, cs.Key, findings);
                }

                if (change is SqlChange sql)
                {
                    var text = sql.Sql;
                    if (truncateOn && TruncateTableRegex().IsMatch(text))
                    {
                        findings.Add(new PolicyCheckFinding("ChangeTruncateTableWarn", truncateSev, $"ChangeSet '{cs.Key}' contains TRUNCATE TABLE.", cs.Key));
                    }

                    if (grantOn && SqlGrantRegex().IsMatch(text))
                    {
                        findings.Add(new PolicyCheckFinding("SqlGrantWarn", grantSev, $"ChangeSet '{cs.Key}' contains a GRANT statement.", cs.Key));
                    }

                    if (revokeOn && SqlRevokeRegex().IsMatch(text))
                    {
                        findings.Add(new PolicyCheckFinding("SqlRevokeWarn", revokeSev, $"ChangeSet '{cs.Key}' contains a REVOKE statement.", cs.Key));
                    }

                    if (selectStarOn && SqlSelectStarRegex().IsMatch(text))
                    {
                        findings.Add(new PolicyCheckFinding("SqlSelectStarWarn", selectStarSev, $"ChangeSet '{cs.Key}' contains SELECT *.", cs.Key));
                    }

                    if (dropSchemaOn && DropSchemaRegex().IsMatch(text))
                    {
                        findings.Add(new PolicyCheckFinding("NoDropSchemaWarn", dropSchemaSev, $"ChangeSet '{cs.Key}' contains DROP SCHEMA/DATABASE.", cs.Key));
                    }
                }
            }
        }

        return activeChecks;
    }

    private static int RunDatabaseChecks(
        DatabaseSnapshot snapshot,
        CheckFilter isEnabled,
        List<PolicyCheckFinding> findings)
    {
        var activeChecks = 0;

        bool namingOn = isEnabled("ObjectNameMustMatch", out var namingSev, out var namingPattern);
        Regex? nameRegex = null;
        if (namingOn)
        {
            activeChecks++;
            nameRegex = GetObjectNameRegex(namingPattern);
        }

        bool noPkOn = isEnabled("TableCreatedWithoutPrimaryKey", out var noPkSev, out _);
        if (noPkOn) activeChecks++;

        foreach (var schema in snapshot.Schemas)
        {
            foreach (var table in schema.Tables)
            {
                if (nameRegex is not null && !nameRegex.IsMatch(table.Name))
                {
                    findings.Add(new PolicyCheckFinding("ObjectNameMustMatch", namingSev, $"Table name '{table.Name}' does not match pattern '{nameRegex}'.", ObjectName: table.Name));
                }

                if (noPkOn && (table.PrimaryKey is null || table.PrimaryKey.ColumnNames.Count == 0))
                {
                    findings.Add(new PolicyCheckFinding("TableCreatedWithoutPrimaryKey", noPkSev, $"Table '{table.Name}' has no primary key.", ObjectName: table.Name));
                }

                if (nameRegex is not null)
                {
                    foreach (var col in table.Columns)
                    {
                        if (!nameRegex.IsMatch(col.Name))
                        {
                            findings.Add(new PolicyCheckFinding("ObjectNameMustMatch", namingSev, $"Column name '{table.Name}.{col.Name}' does not match pattern '{nameRegex}'.", ObjectName: $"{table.Name}.{col.Name}"));
                        }
                    }

                    foreach (var idx in table.Indexes)
                    {
                        if (!nameRegex.IsMatch(idx.Name))
                        {
                            findings.Add(new PolicyCheckFinding("ObjectNameMustMatch", namingSev, $"Index name '{idx.Name}' does not match pattern '{nameRegex}'.", ObjectName: idx.Name));
                        }
                    }
                }
            }
        }

        return activeChecks;
    }

    private static void CheckChangeObjectNames(
        ChangeBase change,
        Regex regex,
        string severity,
        string csKey,
        List<PolicyCheckFinding> findings)
    {
        void Check(string kind, string? name)
        {
            if (!string.IsNullOrWhiteSpace(name) && !regex.IsMatch(name))
            {
                findings.Add(new PolicyCheckFinding("ObjectNameMustMatch", severity, $"{kind} name '{name}' does not match pattern '{regex}'.", csKey, name));
            }
        }

        switch (change)
        {
            case CreateTableChange ct:
                Check("Table", ct.TableName);
                foreach (var c in ct.Columns) Check("Column", c.Name);
                break;
            case AddColumnChange ac:
                foreach (var c in ac.Columns) Check("Column", c.Name);
                break;
            case CreateIndexChange ci:
                Check("Index", ci.IndexName);
                break;
            case CreateViewChange cv:
                Check("View", cv.ViewName);
                break;
            case CreateSequenceChange cs:
                Check("Sequence", cs.SequenceName);
                break;
        }
    }

    private static bool IsBlockingSeverity(string severity) =>
        severity.Equals("CRITICAL", StringComparison.OrdinalIgnoreCase) ||
        severity.Equals("BLOCKER", StringComparison.OrdinalIgnoreCase) ||
        severity.Equals("MAJOR", StringComparison.OrdinalIgnoreCase) ||
        severity.Equals("ERROR", StringComparison.OrdinalIgnoreCase);

    private static HashSet<string> ParseScopes(string? scopeCsv)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(scopeCsv))
        {
            return set;
        }

        foreach (var part in scopeCsv.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            set.Add(part);
        }

        return set;
    }

    private static Dictionary<string, CheckOverride> LoadOverrides(string? settingsFilePath)
    {
        var map = new Dictionary<string, CheckOverride>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(settingsFilePath) || !File.Exists(settingsFilePath))
        {
            return map;
        }

        var content = File.ReadAllText(settingsFilePath).Trim();
        if (content.Length == 0)
        {
            return map;
        }

        if (content.StartsWith('{'))
        {
            using var doc = JsonDocument.Parse(content);
            if (doc.RootElement.TryGetProperty("checks", out var checksArr) && checksArr.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in checksArr.EnumerateArray())
                {
                    if (!item.TryGetProperty("shortName", out var nameProp)) continue;
                    var name = nameProp.GetString();
                    if (string.IsNullOrWhiteSpace(name)) continue;

                    var ov = new CheckOverride();
                    if (item.TryGetProperty("enabled", out var en) && en.ValueKind is JsonValueKind.True or JsonValueKind.False)
                        ov.Enabled = en.GetBoolean();
                    if (item.TryGetProperty("severity", out var sev))
                        ov.Severity = sev.GetString();
                    if (item.TryGetProperty("pattern", out var pat))
                        ov.Pattern = pat.GetString();
                    map[name] = ov;
                }
            }
            else
            {
                foreach (var prop in doc.RootElement.EnumerateObject())
                {
                    if (prop.Value.ValueKind != JsonValueKind.Object) continue;
                    var ov = new CheckOverride();
                    if (prop.Value.TryGetProperty("enabled", out var en) && en.ValueKind is JsonValueKind.True or JsonValueKind.False)
                        ov.Enabled = en.GetBoolean();
                    if (prop.Value.TryGetProperty("severity", out var sev))
                        ov.Severity = sev.GetString();
                    if (prop.Value.TryGetProperty("pattern", out var pat))
                        ov.Pattern = pat.GetString();
                    map[prop.Name] = ov;
                }
            }

            return map;
        }

        // Simple key=value format: CheckName.enabled=false, CheckName.severity=CRITICAL, CheckName.pattern=...
        foreach (var rawLine in content.Split('\n'))
        {
            var line = rawLine.Trim();
            if (line.Length == 0 || line.StartsWith('#')) continue;
            var eq = line.IndexOf('=');
            if (eq <= 0) continue;
            var key = line[..eq].Trim();
            var value = line[(eq + 1)..].Trim();
            var dot = key.IndexOf('.');
            if (dot <= 0) continue;

            var checkName = key[..dot].Trim();
            var field = key[(dot + 1)..].Trim().ToLowerInvariant();
            if (!map.TryGetValue(checkName, out var ov))
            {
                ov = new CheckOverride();
                map[checkName] = ov;
            }

            switch (field)
            {
                case "enabled":
                    if (bool.TryParse(value, out var b)) ov.Enabled = b;
                    break;
                case "severity":
                    ov.Severity = value;
                    break;
                case "pattern":
                    ov.Pattern = value;
                    break;
            }
        }

        return map;
    }

    private delegate bool CheckFilter(string shortName, out string severity, out string? pattern);
}
