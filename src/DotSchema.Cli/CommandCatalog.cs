using System.Collections.Frozen;

namespace DotSchema.Cli;

internal sealed record CommandMetadata(
    string CanonicalName,
    string Category,
    string Summary,
    string Usage,
    string[] Aliases);

internal static class CommandCatalog
{
    public const string Update = "update";
    public const string UpdateSql = "update-sql";
    public const string UpdateCount = "update-count";
    public const string UpdateCountSql = "update-count-sql";
    public const string UpdateToTag = "update-to-tag";
    public const string UpdateToTagSql = "update-to-tag-sql";
    public const string UpdateTestingRollback = "update-testing-rollback";
    public const string UpdateOneChangeSet = "update-one-changeset";
    public const string UpdateOneChangeSetSql = "update-one-changeset-sql";

    public const string Rollback = "rollback";
    public const string RollbackSql = "rollback-sql";
    public const string RollbackCount = "rollback-count";
    public const string RollbackCountSql = "rollback-count-sql";
    public const string RollbackToDate = "rollback-to-date";
    public const string RollbackToDateSql = "rollback-to-date-sql";
    public const string RollbackOneChangeSet = "rollback-one-changeset";
    public const string RollbackOneChangeSetSql = "rollback-one-changeset-sql";
    public const string RollbackOneUpdate = "rollback-one-update";
    public const string RollbackOneUpdateSql = "rollback-one-update-sql";
    public const string FutureRollbackSql = "future-rollback-sql";
    public const string FutureRollbackCountSql = "future-rollback-count-sql";
    public const string FutureRollbackFromTagSql = "future-rollback-from-tag-sql";

    public const string Status = "status";
    public const string UnexpectedChangeSets = "unexpected-changesets";
    public const string Validate = "validate";
    public const string History = "history";
    public const string ChangeLogSync = "changelog-sync";
    public const string ChangeLogSyncSql = "changelog-sync-sql";
    public const string ChangeLogSyncCount = "changelog-sync-count";
    public const string ChangeLogSyncCountSql = "changelog-sync-count-sql";
    public const string ChangeLogSyncToTag = "changelog-sync-to-tag";
    public const string ChangeLogSyncToTagSql = "changelog-sync-to-tag-sql";
    public const string MarkNextChangeSetRan = "mark-next-changeset-ran";
    public const string MarkNextChangeSetRanSql = "mark-next-changeset-ran-sql";
    public const string CalculateChecksum = "calculate-checksum";
    public const string ClearChecksums = "clear-checksums";
    public const string Tag = "tag";
    public const string TagExists = "tag-exists";

    public const string ListLocks = "list-locks";
    public const string ReleaseLocks = "release-locks";

    public const string Snapshot = "snapshot";
    public const string SnapshotReference = "snapshot-reference";
    public const string Diff = "diff";
    public const string DiffChangeLog = "diff-changelog";
    public const string GenerateChangeLog = "generate-changelog";

    public const string DropAll = "drop-all";
    public const string ExecuteSql = "execute-sql";
    public const string DbDoc = "db-doc";
    public const string Checks = "checks";
    public const string ChecksRun = "checks-run";
    public const string ChecksShow = "checks-show";
    public const string Flow = "flow";
    public const string FlowValidate = "flow-validate";
    public const string ConvertChangeLog = "convert-changelog";
    public const string Init = "init";
    public const string Help = "help";
    public const string Version = "version";

    public static readonly IReadOnlyList<CommandMetadata> All =
    [
        // Update
        new(Update, "Update", "Deploy any changes in the changelog file that have not been deployed", "dotschema update --url=... --changelog-file=...", ["update"]),
        new(UpdateSql, "Update", "Generate the SQL to deploy unapplied changesets", "dotschema update-sql --url=... --changelog-file=...", ["update-sql", "updateSQL", "updatesql"]),
        new(UpdateCount, "Update", "Deploy the specified number of pending changesets", "dotschema update-count --count=<n> --url=... --changelog-file=...", ["update-count", "updateCount"]),
        new(UpdateCountSql, "Update", "Generate SQL for the next N pending changesets", "dotschema update-count-sql --count=<n> --url=... --changelog-file=...", ["update-count-sql", "updateCountSQL"]),
        new(UpdateToTag, "Update", "Deploy changesets up to and including the specified tag", "dotschema update-to-tag --tag=<tag> --url=... --changelog-file=...", ["update-to-tag", "updateToTag"]),
        new(UpdateToTagSql, "Update", "Generate SQL for changesets up to the specified tag", "dotschema update-to-tag-sql --tag=<tag> --url=... --changelog-file=...", ["update-to-tag-sql", "updateToTagSQL"]),
        new(UpdateTestingRollback, "Update", "Deploy pending changes, roll them back, and re-deploy", "dotschema update-testing-rollback --url=... --changelog-file=...", ["update-testing-rollback", "updateTestingRollback"]),
        new(UpdateOneChangeSet, "Update", "Deploy a single specified changeset", "dotschema update-one-changeset --changeset-id=<id> --changeset-author=<author>", ["update-one-changeset", "updateOneChangeSet", "updateOneChangeset"]),
        new(UpdateOneChangeSetSql, "Update", "Generate SQL to deploy a single specified changeset", "dotschema update-one-changeset-sql --changeset-id=<id> --changeset-author=<author>", ["update-one-changeset-sql", "updateOneChangeSetSQL", "updateOneChangesetSql"]),

        // Rollback
        new(Rollback, "Rollback", "Roll back changesets applied after the specified tag", "dotschema rollback --tag=<tag> --url=... --changelog-file=...", ["rollback"]),
        new(RollbackSql, "Rollback", "Generate SQL to roll back changesets to the specified tag", "dotschema rollback-sql --tag=<tag> --url=... --changelog-file=...", ["rollback-sql", "rollbackSQL"]),
        new(RollbackCount, "Rollback", "Roll back the last N deployed changesets", "dotschema rollback-count --count=<n> --url=... --changelog-file=...", ["rollback-count", "rollbackCount"]),
        new(RollbackCountSql, "Rollback", "Generate SQL to roll back the last N deployed changesets", "dotschema rollback-count-sql --count=<n> --url=... --changelog-file=...", ["rollback-count-sql", "rollbackCountSQL"]),
        new(RollbackToDate, "Rollback", "Roll back changesets deployed after the specified date", "dotschema rollback-to-date --date=<iso-date> --url=... --changelog-file=...", ["rollback-to-date", "rollbackToDate"]),
        new(RollbackToDateSql, "Rollback", "Generate SQL to roll back changesets deployed after a date", "dotschema rollback-to-date-sql --date=<iso-date> --url=... --changelog-file=...", ["rollback-to-date-sql", "rollbackToDateSQL"]),
        new(RollbackOneChangeSet, "Rollback", "Roll back a single specified changeset", "dotschema rollback-one-changeset --changeset-id=<id> --changeset-author=<author> [--force]", ["rollback-one-changeset", "rollbackOneChangeSet", "rollbackOneChangeset"]),
        new(RollbackOneChangeSetSql, "Rollback", "Generate SQL to roll back a single specified changeset", "dotschema rollback-one-changeset-sql --changeset-id=<id> --changeset-author=<author>", ["rollback-one-changeset-sql", "rollbackOneChangeSetSQL", "rollbackOneChangesetSql"]),
        new(RollbackOneUpdate, "Rollback", "Roll back all changesets from a single update deployment", "dotschema rollback-one-update [--deployment-id=<id>] [--force]", ["rollback-one-update", "rollbackOneUpdate"]),
        new(RollbackOneUpdateSql, "Rollback", "Generate SQL to roll back a single update deployment", "dotschema rollback-one-update-sql [--deployment-id=<id>]", ["rollback-one-update-sql", "rollbackOneUpdateSQL"]),
        new(FutureRollbackSql, "Rollback", "Generate SQL to roll back all currently unapplied changesets", "dotschema future-rollback-sql --url=... --changelog-file=...", ["future-rollback-sql", "futureRollbackSQL"]),
        new(FutureRollbackCountSql, "Rollback", "Generate SQL to roll back the next N unapplied changesets", "dotschema future-rollback-count-sql --count=<n> --url=... --changelog-file=...", ["future-rollback-count-sql", "futureRollbackCountSQL"]),
        new(FutureRollbackFromTagSql, "Rollback", "Generate SQL to roll back changes from a tag onward", "dotschema future-rollback-from-tag-sql --tag=<tag> --url=... --changelog-file=...", ["future-rollback-from-tag-sql", "futureRollbackFromTagSQL"]),

        // Status / Sync / Validate
        new(Status, "Status & Sync", "List changesets that have not yet been deployed", "dotschema status [--verbose] --url=... --changelog-file=...", ["status"]),
        new(UnexpectedChangeSets, "Status & Sync", "List changesets run in the database that are missing from changelog", "dotschema unexpected-changesets [--verbose]", ["unexpected-changesets", "unexpectedChangeSets", "unexpectedChangesets"]),
        new(Validate, "Status & Sync", "Validate changelog syntax, checksums, and preconditions", "dotschema validate --url=... --changelog-file=...", ["validate"]),
        new(History, "Status & Sync", "Display deployment history from DATABASECHANGELOG", "dotschema history --url=...", ["history"]),
        new(ChangeLogSync, "Status & Sync", "Mark all pending changesets as executed without running them", "dotschema changelog-sync --url=... --changelog-file=...", ["changelog-sync", "changeLogSync", "changelogSync"]),
        new(ChangeLogSyncSql, "Status & Sync", "Generate SQL to mark all pending changesets as executed", "dotschema changelog-sync-sql --url=... --changelog-file=...", ["changelog-sync-sql", "changeLogSyncSQL", "changelogSyncSql"]),
        new(ChangeLogSyncCount, "Status & Sync", "Mark the next N pending changesets as executed", "dotschema changelog-sync-count --count=<n>", ["changelog-sync-count", "changeLogSyncCount", "changelogSyncCount"]),
        new(ChangeLogSyncCountSql, "Status & Sync", "Generate SQL to mark the next N pending changesets as executed", "dotschema changelog-sync-count-sql --count=<n>", ["changelog-sync-count-sql", "changeLogSyncCountSQL", "changelogSyncCountSql"]),
        new(ChangeLogSyncToTag, "Status & Sync", "Mark pending changesets up to a tag as executed", "dotschema changelog-sync-to-tag --tag=<tag>", ["changelog-sync-to-tag", "changeLogSyncToTag", "changelogSyncToTag"]),
        new(ChangeLogSyncToTagSql, "Status & Sync", "Generate SQL to mark pending changesets up to a tag as executed", "dotschema changelog-sync-to-tag-sql --tag=<tag>", ["changelog-sync-to-tag-sql", "changeLogSyncToTagSQL", "changelogSyncToTagSql"]),
        new(MarkNextChangeSetRan, "Status & Sync", "Mark the next pending changeset as executed", "dotschema mark-next-changeset-ran", ["mark-next-changeset-ran", "markNextChangeSetRan", "markNextChangesetRan"]),
        new(MarkNextChangeSetRanSql, "Status & Sync", "Generate SQL to mark the next pending changeset as executed", "dotschema mark-next-changeset-ran-sql", ["mark-next-changeset-ran-sql", "markNextChangeSetRanSQL", "markNextChangesetRanSql"]),
        new(CalculateChecksum, "Status & Sync", "Calculate and display the checksum for a changeset", "dotschema calculate-checksum --changeset-identifier=<path::id::author>", ["calculate-checksum", "calculateCheckSum", "calculateChecksum"]),
        new(ClearChecksums, "Status & Sync", "Clear all stored checksums in DATABASECHANGELOG", "dotschema clear-checksums --url=...", ["clear-checksums", "clearCheckSums", "clearChecksums"]),
        new(Tag, "Status & Sync", "Tag the current database state", "dotschema tag --tag=<tag> --url=...", ["tag"]),
        new(TagExists, "Status & Sync", "Check whether the specified tag exists", "dotschema tag-exists --tag=<tag> --url=...", ["tag-exists", "tagExists"]),

        // Locks
        new(ListLocks, "Locks", "List active changelog locks", "dotschema list-locks --url=...", ["list-locks", "listLocks"]),
        new(ReleaseLocks, "Locks", "Force-release all changelog locks", "dotschema release-locks --url=...", ["release-locks", "releaseLocks"]),

        // Snapshot & Diff
        new(Snapshot, "Snapshot & Diff", "Capture a structural snapshot of the target database", "dotschema snapshot [--format=json|yaml|txt] [--schemas=...]", ["snapshot"]),
        new(SnapshotReference, "Snapshot & Diff", "Capture a structural snapshot of the reference database", "dotschema snapshot-reference --reference-url=... [--format=json|yaml|txt]", ["snapshot-reference", "snapshotReference"]),
        new(Diff, "Snapshot & Diff", "Compare reference and target databases", "dotschema diff --reference-url=... --url=... [--diff-types=...] [--format=text|json]", ["diff"]),
        new(DiffChangeLog, "Snapshot & Diff", "Generate a changelog representing differences between databases", "dotschema diff-changelog --reference-url=... --url=... --changelog-file=...", ["diff-changelog", "diffChangeLog", "diffChangelog"]),
        new(GenerateChangeLog, "Snapshot & Diff", "Generate a changelog from an existing database schema", "dotschema generate-changelog --url=... --changelog-file=...", ["generate-changelog", "generateChangeLog", "generateChangelog"]),

        // Utility
        new(DropAll, "Utility", "Drop all database objects owned by the target schema(s)", "dotschema drop-all --url=... [--schemas=...]", ["drop-all", "dropAll"]),
        new(ExecuteSql, "Utility", "Execute ad-hoc SQL or a SQL file against the target database", "dotschema execute-sql (--sql=... | --sql-file=...) [--delimiter=...]", ["execute-sql", "executeSql", "executeSQL"]),
        new(DbDoc, "Utility", "Generate HTML documentation for the changelog", "dotschema db-doc --output-directory=<dir> --changelog-file=...", ["db-doc", "dbDoc"]),
        new(Checks, "Utility", "Run or inspect policy checks (`checks run`, `checks show`)", "dotschema checks [run|show] [--checks-scope=...] [--format=text|json]", ["checks"]),
        new(ChecksRun, "Utility", "Run policy checks against the changelog/database", "dotschema checks-run [--checks-scope=...] [--format=text|json]", ["checks-run", "checksRun"]),
        new(ChecksShow, "Utility", "Show available policy checks", "dotschema checks-show [--format=text|json]", ["checks-show", "checksShow"]),
        new(Flow, "Utility", "Execute or validate a workflow YAML file (`flow`, `flow validate`)", "dotschema flow [validate] --flow-file=<file>", ["flow"]),
        new(FlowValidate, "Utility", "Validate a workflow YAML file", "dotschema flow-validate --flow-file=<file>", ["flow-validate", "flowValidate"]),
        new(ConvertChangeLog, "Utility", "Convert a changelog between XML, YAML, JSON, and SQL", "dotschema convert-changelog --changelog-file=<src> --output-file=<dst> [--target-format=...]", ["convert-changelog", "convertChangeLog", "convertChangelog"]),
        new(Init, "Utility", "Initialize a new DotSchema project (`init project`)", "dotschema init [project] [--project-dir=<dir>] [--force]", ["init"]),
        new(Help, "Utility", "Show help information", "dotschema help [command]", ["help"]),
        new(Version, "Utility", "Show DotSchema CLI version", "dotschema version", ["version"])
    ];

    private static readonly FrozenDictionary<string, CommandMetadata> Lookup = BuildLookup();

    private static FrozenDictionary<string, CommandMetadata> BuildLookup()
    {
        var map = new Dictionary<string, CommandMetadata>(StringComparer.OrdinalIgnoreCase);
        foreach (var cmd in All)
        {
            map[cmd.CanonicalName] = cmd;
            foreach (var alias in cmd.Aliases)
            {
                map[alias] = cmd;
            }
        }
        return map.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);
    }

    public static bool TryResolve(string command, out CommandMetadata? metadata)
    {
        if (Lookup.TryGetValue(command, out metadata))
        {
            return true;
        }

        if (command.IndexOf('_') < 0)
        {
            return false;
        }

        var normalized = command.Replace('_', '-');
        return Lookup.TryGetValue(normalized, out metadata);
    }

    public static string RenderGlobalHelp(string version)
    {
        var sb = new System.Text.StringBuilder();
        sb.AppendLine($"DotSchema {version} — .NET Native AOT Database Migration CLI");
        sb.AppendLine();
        sb.AppendLine("Usage:");
        sb.AppendLine("  dotschema [global-options] <command> [command-options]");
        sb.AppendLine("  dotschema help <command>");
        sb.AppendLine();

        string? currentCategory = null;
        foreach (var cmd in All)
        {
            if (cmd.Category != currentCategory)
            {
                currentCategory = cmd.Category;
                sb.AppendLine($"{currentCategory} Commands:");
            }

            sb.AppendLine($"  {cmd.CanonicalName,-28} {cmd.Summary}");
        }

        sb.AppendLine();
        sb.AppendLine("Global Options (both --kebab-case and --camelCase supported):");
        sb.AppendLine("  --url, --target-url <url>                 Target database connection URL");
        sb.AppendLine("  --username <user>                         Target database username");
        sb.AppendLine("  --password <pass>                         Target database password");
        sb.AppendLine("  --dialect, --driver <name>                Explicit SQL dialect override");
        sb.AppendLine("  --changelog-file, --changeLogFile <path>  Path to root changelog file");
        sb.AppendLine("  --defaults-file, --defaultsFile <path>    Path to properties defaults file");
        sb.AppendLine("  --context-filter, --contexts <expr>       Context filter expression");
        sb.AppendLine("  --label-filter, --labels <expr>           Label filter expression");
        sb.AppendLine("  --default-schema-name <name>              Default target schema");
        sb.AppendLine("  --default-catalog-name <name>             Default target catalog");
        sb.AppendLine("  --database-changelog-table-name <name>    Tracking table (default: DATABASECHANGELOG)");
        sb.AppendLine("  --database-changelog-lock-table-name <n>  Lock table (default: DATABASECHANGELOGLOCK)");
        sb.AppendLine("  --reference-url <url>                     Reference database URL for diff/snapshot");
        sb.AppendLine("  --reference-username <user>               Reference database username");
        sb.AppendLine("  --reference-password <pass>               Reference database password");
        sb.AppendLine("  --reference-dialect <name>                Reference SQL dialect override");
        sb.AppendLine("  --reference-default-schema-name <name>    Reference default schema");
        sb.AppendLine("  --search-path <paths>                     Search path(s) for resolving changelogs");
        sb.AppendLine("  --output-file <path>                      Write command output to file");
        sb.AppendLine("  --format <text|json|yaml>                 Output format");
        sb.AppendLine("  --checks-settings-file <path>             Policy checks settings file");
        sb.AppendLine("  --log-level <level>                       Log level");
        sb.AppendLine("  --log-format <format>                     Log format");
        sb.AppendLine("  -Dkey=value                               Changelog property override (repeatable)");
        sb.AppendLine("  --changelog-property=key=value            Changelog property override (repeatable)");
        sb.AppendLine("  --strict                                  Enable strict validation mode");
        sb.AppendLine("  --dry-run                                 Simulate execution without committing");
        sb.AppendLine("  --verbose                                 Verbose output");
        sb.AppendLine("  -h, --help                                Show help");
        sb.AppendLine("  -v, --version                             Show version");
        sb.AppendLine();
        sb.AppendLine("Precedence: CLI args > DOTSCHEMA_* / LIQUIBASE_* env vars > defaults file > built-in defaults");
        return sb.ToString();
    }

    public static string RenderCommandHelp(CommandMetadata cmd)
    {
        var sb = new System.Text.StringBuilder();
        sb.AppendLine($"{cmd.CanonicalName}: {cmd.Summary}");
        sb.AppendLine();
        sb.AppendLine("Usage:");
        sb.AppendLine($"  {cmd.Usage}");
        if (cmd.Aliases.Length > 1)
        {
            sb.AppendLine();
            sb.AppendLine($"Aliases: {string.Join(", ", cmd.Aliases)}");
        }
        return sb.ToString();
    }
}
