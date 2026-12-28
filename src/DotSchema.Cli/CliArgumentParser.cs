using System.Collections;
using System.Globalization;
using System.Text;
using DotSchema.Core.Abstractions;
using DotSchema.Core.Exceptions;

namespace DotSchema.Cli;

public sealed class CliArgumentParser
{
    private const string DefaultsFileKey = "defaults-file";

    private static readonly HashSet<string> BooleanFlags = new(StringComparer.OrdinalIgnoreCase)
    {
        "strict",
        "dry-run",
        "verbose",
        "force",
        "help",
        "version"
    };

    private static readonly Dictionary<string, string> FlagAliases = new(StringComparer.OrdinalIgnoreCase)
    {
        // Connection & core config
        ["url"] = "url",
        ["target-url"] = "url",
        ["targetUrl"] = "url",
        ["connection-url"] = "url",
        ["connectionUrl"] = "url",

        ["username"] = "username",
        ["user"] = "username",
        ["target-username"] = "username",
        ["targetUsername"] = "username",

        ["password"] = "password",
        ["target-password"] = "password",
        ["targetPassword"] = "password",

        ["dialect"] = "dialect",
        ["driver"] = "dialect",
        ["target-dialect"] = "dialect",
        ["targetDialect"] = "dialect",

        ["changelog-file"] = "changelog-file",
        ["changeLogFile"] = "changelog-file",
        ["changelogFile"] = "changelog-file",

        ["defaults-file"] = "defaults-file",
        ["defaultsFile"] = "defaults-file",

        ["default-schema-name"] = "default-schema-name",
        ["defaultSchemaName"] = "default-schema-name",
        ["target-default-schema-name"] = "default-schema-name",
        ["targetDefaultSchemaName"] = "default-schema-name",
        ["schema"] = "default-schema-name",

        ["default-catalog-name"] = "default-catalog-name",
        ["defaultCatalogName"] = "default-catalog-name",
        ["catalog"] = "default-catalog-name",

        ["liquibase-schema-name"] = "liquibase-schema-name",
        ["liquibaseSchemaName"] = "liquibase-schema-name",
        ["dotschema-schema-name"] = "liquibase-schema-name",
        ["dotschemaSchemaName"] = "liquibase-schema-name",

        ["liquibase-catalog-name"] = "liquibase-catalog-name",
        ["liquibaseCatalogName"] = "liquibase-catalog-name",
        ["dotschema-catalog-name"] = "liquibase-catalog-name",
        ["dotschemaCatalogName"] = "liquibase-catalog-name",

        ["database-changelog-table-name"] = "database-changelog-table-name",
        ["databaseChangeLogTableName"] = "database-changelog-table-name",
        ["databaseChangelogTableName"] = "database-changelog-table-name",
        ["changelog-table-name"] = "database-changelog-table-name",
        ["changeLogTableName"] = "database-changelog-table-name",

        ["database-changelog-lock-table-name"] = "database-changelog-lock-table-name",
        ["databaseChangeLogLockTableName"] = "database-changelog-lock-table-name",
        ["databaseChangelogLockTableName"] = "database-changelog-lock-table-name",
        ["changelog-lock-table-name"] = "database-changelog-lock-table-name",
        ["changeLogLockTableName"] = "database-changelog-lock-table-name",

        ["context-filter"] = "context-filter",
        ["contextFilter"] = "context-filter",
        ["contexts"] = "context-filter",

        ["label-filter"] = "label-filter",
        ["labelFilter"] = "label-filter",
        ["labels"] = "label-filter",

        ["reference-url"] = "reference-url",
        ["referenceUrl"] = "reference-url",
        ["reference-username"] = "reference-username",
        ["referenceUsername"] = "reference-username",
        ["reference-password"] = "reference-password",
        ["referencePassword"] = "reference-password",
        ["reference-dialect"] = "reference-dialect",
        ["referenceDialect"] = "reference-dialect",
        ["reference-driver"] = "reference-dialect",
        ["referenceDriver"] = "reference-dialect",
        ["reference-default-schema-name"] = "reference-default-schema-name",
        ["referenceDefaultSchemaName"] = "reference-default-schema-name",
        ["reference-schema"] = "reference-default-schema-name",
        ["referenceSchema"] = "reference-default-schema-name",

        ["output-file"] = "output-file",
        ["outputFile"] = "output-file",

        ["search-path"] = "search-path",
        ["searchPath"] = "search-path",
        ["classpath"] = "search-path",

        ["lock-wait-time-seconds"] = "lock-wait-time-seconds",
        ["lockWaitTimeSeconds"] = "lock-wait-time-seconds",
        ["changelog-lock-wait-time-in-minutes"] = "changelog-lock-wait-time-in-minutes",
        ["changeLogLockWaitTimeInMinutes"] = "changelog-lock-wait-time-in-minutes",

        ["lock-poll-rate-seconds"] = "lock-poll-rate-seconds",
        ["lockPollRateSeconds"] = "lock-poll-rate-seconds",
        ["changelog-lock-poll-rate"] = "lock-poll-rate-seconds",
        ["changeLogLockPollRate"] = "lock-poll-rate-seconds",

        ["strict"] = "strict",
        ["dry-run"] = "dry-run",
        ["dryRun"] = "dry-run",

        // Command-specific flags
        ["diff-types"] = "diff-types",
        ["diffTypes"] = "diff-types",
        ["format"] = "format",
        ["verbose"] = "verbose",
        ["count"] = "count",
        ["tag"] = "tag",
        ["date"] = "date",
        ["rollback-to-date"] = "date",
        ["rollbackToDate"] = "date",
        ["changeset-id"] = "changeset-id",
        ["changeSetId"] = "changeset-id",
        ["changesetId"] = "changeset-id",
        ["changeset-author"] = "changeset-author",
        ["changeSetAuthor"] = "changeset-author",
        ["changesetAuthor"] = "changeset-author",
        ["changeset-path"] = "changeset-path",
        ["changeSetPath"] = "changeset-path",
        ["changesetPath"] = "changeset-path",
        ["changeset-identifier"] = "changeset-identifier",
        ["changeSetIdentifier"] = "changeset-identifier",
        ["changeset-key"] = "changeset-identifier",
        ["changesetKey"] = "changeset-identifier",
        ["deployment-id"] = "deployment-id",
        ["deploymentId"] = "deployment-id",
        ["force"] = "force",
        ["sql"] = "sql",
        ["sql-file"] = "sql-file",
        ["sqlFile"] = "sql-file",
        ["delimiter"] = "delimiter",
        ["end-delimiter"] = "delimiter",
        ["endDelimiter"] = "delimiter",
        ["schemas"] = "schemas",
        ["output-directory"] = "output-directory",
        ["outputDirectory"] = "output-directory",
        ["author"] = "author",
        ["flow-file"] = "flow-file",
        ["flowFile"] = "flow-file",
        ["checks-scope"] = "checks-scope",
        ["checksScope"] = "checks-scope",
        ["checks-settings-file"] = "checks-settings-file",
        ["checksSettingsFile"] = "checks-settings-file",
        ["log-level"] = "log-level",
        ["logLevel"] = "log-level",
        ["log-format"] = "log-format",
        ["logFormat"] = "log-format",
        ["source-changelog-file"] = "source-changelog-file",
        ["sourceChangeLogFile"] = "source-changelog-file",
        ["sourceChangelogFile"] = "source-changelog-file",
        ["target-changelog-file"] = "target-changelog-file",
        ["targetChangeLogFile"] = "target-changelog-file",
        ["targetChangelogFile"] = "target-changelog-file",
        ["target-format"] = "target-format",
        ["targetFormat"] = "target-format",
        ["project-dir"] = "project-dir",
        ["projectDir"] = "project-dir",
        ["help"] = "help",
        ["version"] = "version"
    };

    private static readonly string[] PropertyPrefixes =
    [
        "parameter.",
        "changelog-property.",
        "changeLogProperty.",
        "changelogProperty."
    ];

    private readonly IPropertiesFileParser _propertiesParser;
    private readonly IReadOnlyDictionary<string, string> _environmentVariables;
    private readonly string _workingDirectory;
    private readonly Func<string, bool> _fileExists;
    private readonly Func<string, string> _readAllText;

    public CliArgumentParser(
        IPropertiesFileParser? propertiesParser = null,
        IReadOnlyDictionary<string, string>? environmentVariables = null,
        string? workingDirectory = null,
        Func<string, bool>? fileExists = null,
        Func<string, string>? readAllText = null)
    {
        _propertiesParser = propertiesParser ?? FallbackPropertiesFileParser.Instance;
        _environmentVariables = environmentVariables ?? ReadSystemEnvironmentVariables();
        _workingDirectory = workingDirectory ?? Directory.GetCurrentDirectory();
        _fileExists = fileExists ?? File.Exists;
        _readAllText = readAllText ?? File.ReadAllText;
    }

    public CliOptions Parse(IReadOnlyList<string> args)
    {
        var cliValues = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var cliProperties = new Dictionary<string, string>(StringComparer.Ordinal);
        var positionals = new List<string>();
        string? rawCommand = null;
        var stopFlagParsing = false;
        var showHelp = false;
        var showVersion = false;

        for (var i = 0; i < args.Count; i++)
        {
            var token = args[i];

            if (stopFlagParsing)
            {
                AssignPositional(token, ref rawCommand, positionals);
                continue;
            }

            if (token == "--")
            {
                stopFlagParsing = true;
                continue;
            }

            if (token is "-h" or "--help")
            {
                showHelp = true;
                continue;
            }

            if (token is "-v" or "--version")
            {
                showVersion = true;
                continue;
            }

            if (token.StartsWith("-D", StringComparison.Ordinal))
            {
                string assignment;
                if (token.Length > 2)
                {
                    assignment = token[2..];
                }
                else
                {
                    if (i + 1 >= args.Count)
                    {
                        throw new ConfigurationException("Option '-D' requires a 'key=value' argument.");
                    }
                    assignment = args[++i];
                }

                ParsePropertyAssignment(assignment, cliProperties, "-D");
                continue;
            }

            if (token.StartsWith("--", StringComparison.Ordinal))
            {
                var body = token[2..];
                var eqIndex = body.IndexOf('=');
                string rawKey;
                string? inlineValue = null;

                if (eqIndex >= 0)
                {
                    rawKey = body[..eqIndex];
                    inlineValue = body[(eqIndex + 1)..];
                }
                else
                {
                    rawKey = body;
                }

                if (IsChangeLogPropertyFlag(rawKey))
                {
                    var assignment = inlineValue;
                    if (assignment is null)
                    {
                        if (i + 1 >= args.Count)
                        {
                            throw new ConfigurationException($"Option '--{rawKey}' requires a 'key=value' argument.");
                        }
                        assignment = args[++i];
                    }

                    ParsePropertyAssignment(assignment, cliProperties, $"--{rawKey}");
                    continue;
                }

                if (TryCanonicalizeFlag(rawKey, out var canonicalKey))
                {
                    if (canonicalKey == "help")
                    {
                        showHelp = inlineValue is null || ParseBool(inlineValue, "--help");
                        continue;
                    }

                    if (canonicalKey == "version")
                    {
                        showVersion = inlineValue is null || ParseBool(inlineValue, "--version");
                        continue;
                    }

                    if (inlineValue is not null)
                    {
                        cliValues[canonicalKey] = inlineValue;
                    }
                    else if (BooleanFlags.Contains(canonicalKey))
                    {
                        cliValues[canonicalKey] = "true";
                    }
                    else
                    {
                        if (i + 1 >= args.Count)
                        {
                            throw new ConfigurationException($"Option '--{rawKey}' requires a value.");
                        }
                        cliValues[canonicalKey] = args[++i];
                    }

                    continue;
                }

                throw new ConfigurationException($"Unknown option '--{rawKey}'. Use '--help' to see available options.");
            }

            if (token.StartsWith('-') && token.Length > 1)
            {
                throw new ConfigurationException($"Unknown short option '{token}'. Use '--help' to see available options.");
            }

            AssignPositional(token, ref rawCommand, positionals);
        }

        // Layer 1: Extract environment variables (LIQUIBASE_* lowest, DOTSCHEMA_* overrides)
        var envValues = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var envProperties = new Dictionary<string, string>(StringComparer.Ordinal);
        LoadEnvironmentVariables(envValues, envProperties);

        // Layer 2: Resolve defaults file path (CLI > env > auto-discovery dotschema.properties / liquibase.properties)
        var explicitDefaultsFile =
            GetValue(cliValues, DefaultsFileKey) ??
            GetValue(envValues, DefaultsFileKey);

        var defaultsValues = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var defaultsProperties = new Dictionary<string, string>(StringComparer.Ordinal);
        string? resolvedDefaultsFile = null;

        if (!string.IsNullOrWhiteSpace(explicitDefaultsFile))
        {
            resolvedDefaultsFile = explicitDefaultsFile;
            if (!_fileExists(resolvedDefaultsFile))
            {
                throw new ConfigurationException($"Defaults file not found: '{resolvedDefaultsFile}'.");
            }
            LoadPropertiesFile(resolvedDefaultsFile, defaultsValues, defaultsProperties);
        }
        else
        {
            var dotSchemaProps = Path.Combine(_workingDirectory, "dotschema.properties");
            var liquibaseProps = Path.Combine(_workingDirectory, "liquibase.properties");
            if (_fileExists(dotSchemaProps))
            {
                resolvedDefaultsFile = dotSchemaProps;
                LoadPropertiesFile(resolvedDefaultsFile, defaultsValues, defaultsProperties);
            }
            else if (_fileExists(liquibaseProps))
            {
                resolvedDefaultsFile = liquibaseProps;
                LoadPropertiesFile(resolvedDefaultsFile, defaultsValues, defaultsProperties);
            }
        }

        // Layer 3: Merge with strict precedence: CLI > env > defaults file
        var merged = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        MergeInto(defaultsValues, merged);
        MergeInto(envValues, merged);
        MergeInto(cliValues, merged);

        var mergedProperties = new Dictionary<string, string>(StringComparer.Ordinal);
        MergeInto(defaultsProperties, mergedProperties);
        MergeInto(envProperties, mergedProperties);
        MergeInto(cliProperties, mergedProperties);

        // Resolve command & subcommand
        string? canonicalCommand = null;
        string? subCommand = null;
        var remainingPositionals = positionals;

        if (rawCommand is not null)
        {
            if (CommandCatalog.TryResolve(rawCommand, out var metadata) && metadata is not null)
            {
                canonicalCommand = metadata.CanonicalName;
                if (canonicalCommand == CommandCatalog.Help)
                {
                    showHelp = true;
                }
                else if (canonicalCommand == CommandCatalog.Version)
                {
                    showVersion = true;
                }
                else if (canonicalCommand is CommandCatalog.Init or CommandCatalog.Checks or CommandCatalog.Flow
                    && positionals.Count > 0)
                {
                    var candidate = positionals[0];
                    if (IsRecognizedSubCommand(canonicalCommand, candidate))
                    {
                        subCommand = candidate.ToLowerInvariant();
                        remainingPositionals = positionals.GetRange(1, positionals.Count - 1);
                    }
                }
            }
            else if (!showHelp && !showVersion)
            {
                // Keep rawCommand as-is so CliApp can emit a clean unknown command error
                canonicalCommand = null;
            }
        }

        var lockWaitSeconds = ParseLockWaitSeconds(merged);
        var lockPollSeconds = ParseOptionalPositiveInt(merged, "lock-poll-rate-seconds") ?? 1;

        var config = new DotSchemaConfiguration
        {
            Url = GetValue(merged, "url"),
            Username = GetValue(merged, "username"),
            Password = GetValue(merged, "password"),
            Dialect = GetValue(merged, "dialect"),
            ChangeLogFile = GetValue(merged, "changelog-file"),
            DefaultSchemaName = GetValue(merged, "default-schema-name"),
            DefaultCatalogName = GetValue(merged, "default-catalog-name"),
            LiquibaseSchemaName = GetValue(merged, "liquibase-schema-name"),
            LiquibaseCatalogName = GetValue(merged, "liquibase-catalog-name"),
            ChangeLogTableName = GetValue(merged, "database-changelog-table-name") ?? "DATABASECHANGELOG",
            ChangeLogLockTableName = GetValue(merged, "database-changelog-lock-table-name") ?? "DATABASECHANGELOGLOCK",
            Contexts = GetValue(merged, "context-filter"),
            LabelFilter = GetValue(merged, "label-filter"),
            ReferenceUrl = GetValue(merged, "reference-url"),
            ReferenceUsername = GetValue(merged, "reference-username"),
            ReferencePassword = GetValue(merged, "reference-password"),
            ReferenceDialect = GetValue(merged, "reference-dialect"),
            ReferenceDefaultSchemaName = GetValue(merged, "reference-default-schema-name"),
            OutputFile = GetValue(merged, "output-file"),
            SearchPath = GetValue(merged, "search-path"),
            DefaultsFile = resolvedDefaultsFile,
            LockWaitTimeSeconds = lockWaitSeconds,
            LockPollRateSeconds = lockPollSeconds,
            Strict = ParseOptionalBool(merged, "strict"),
            DryRun = ParseOptionalBool(merged, "dry-run"),
            ChangeLogProperties = mergedProperties
        };

        return new CliOptions
        {
            RawCommand = rawCommand,
            CanonicalCommand = canonicalCommand,
            SubCommand = subCommand,
            ShowHelp = showHelp,
            ShowVersion = showVersion,
            Configuration = config,
            Count = ParseOptionalInt(merged, "count"),
            Tag = GetValue(merged, "tag"),
            Date = GetValue(merged, "date"),
            ChangeSetId = GetValue(merged, "changeset-id"),
            ChangeSetAuthor = GetValue(merged, "changeset-author"),
            ChangeSetPath = GetValue(merged, "changeset-path"),
            ChangeSetIdentifier = GetValue(merged, "changeset-identifier"),
            DeploymentId = GetValue(merged, "deployment-id"),
            Force = ParseOptionalBool(merged, "force"),
            Verbose = ParseOptionalBool(merged, "verbose"),
            Sql = GetValue(merged, "sql"),
            SqlFile = GetValue(merged, "sql-file"),
            Delimiter = GetValue(merged, "delimiter"),
            Schemas = GetValue(merged, "schemas"),
            DiffTypes = GetValue(merged, "diff-types"),
            Format = GetValue(merged, "format"),
            OutputDirectory = GetValue(merged, "output-directory"),
            Author = GetValue(merged, "author"),
            FlowFile = GetValue(merged, "flow-file"),
            ChecksScope = GetValue(merged, "checks-scope"),
            ChecksSettingsFile = GetValue(merged, "checks-settings-file"),
            LogLevel = GetValue(merged, "log-level"),
            LogFormat = GetValue(merged, "log-format"),
            SourceChangeLogFile = GetValue(merged, "source-changelog-file"),
            TargetChangeLogFile = GetValue(merged, "target-changelog-file"),
            TargetFormat = GetValue(merged, "target-format"),
            ProjectDir = GetValue(merged, "project-dir"),
            PositionalArgs = remainingPositionals
        };
    }

    private static bool IsRecognizedSubCommand(string canonicalCommand, string candidate) => canonicalCommand switch
    {
        CommandCatalog.Init => candidate.Equals("project", StringComparison.OrdinalIgnoreCase),
        CommandCatalog.Checks => candidate.Equals("run", StringComparison.OrdinalIgnoreCase)
            || candidate.Equals("show", StringComparison.OrdinalIgnoreCase),
        CommandCatalog.Flow => candidate.Equals("run", StringComparison.OrdinalIgnoreCase)
            || candidate.Equals("validate", StringComparison.OrdinalIgnoreCase),
        _ => false
    };

    private static void AssignPositional(string token, ref string? rawCommand, List<string> positionals)
    {
        if (rawCommand is null)
        {
            rawCommand = token;
        }
        else
        {
            positionals.Add(token);
        }
    }

    private static bool IsChangeLogPropertyFlag(string rawKey)
    {
        return rawKey.Equals("changelog-property", StringComparison.OrdinalIgnoreCase)
            || rawKey.Equals("changeLogProperty", StringComparison.OrdinalIgnoreCase)
            || rawKey.Equals("changelogProperty", StringComparison.OrdinalIgnoreCase)
            || rawKey.Equals("parameter", StringComparison.OrdinalIgnoreCase);
    }

    private static void ParsePropertyAssignment(string assignment, Dictionary<string, string> target, string flagName)
    {
        var eq = assignment.IndexOf('=');
        if (eq <= 0)
        {
            throw new ConfigurationException($"Option '{flagName}' expects 'key=value', got '{assignment}'.");
        }

        var key = assignment[..eq].Trim();
        var value = assignment[(eq + 1)..];
        if (key.Length == 0)
        {
            throw new ConfigurationException($"Option '{flagName}' requires a non-empty property key.");
        }

        target[key] = value;
    }

    private static bool TryCanonicalizeFlag(string rawKey, out string canonicalKey)
    {
        if (FlagAliases.TryGetValue(rawKey, out canonicalKey!))
        {
            return true;
        }

        // Normalize underscore or dotted forms to kebab-case for lookup
        var normalized = NormalizeKeyToKebab(rawKey);
        if (FlagAliases.TryGetValue(normalized, out canonicalKey!))
        {
            return true;
        }

        canonicalKey = string.Empty;
        return false;
    }

    private void LoadEnvironmentVariables(
        Dictionary<string, string> envValues,
        Dictionary<string, string> envProperties)
    {
        // Process LIQUIBASE_* first so DOTSCHEMA_* always wins regardless of enumeration order.
        ApplyEnvPrefix("LIQUIBASE_", envValues, envProperties);
        ApplyEnvPrefix("DOTSCHEMA_", envValues, envProperties);
    }

    private void ApplyEnvPrefix(
        string prefix,
        Dictionary<string, string> envValues,
        Dictionary<string, string> envProperties)
    {
        foreach (var kvp in _environmentVariables)
        {
            if (!kvp.Key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var rest = kvp.Key[prefix.Length..];
            if (rest.StartsWith("COMMAND_", StringComparison.OrdinalIgnoreCase))
            {
                rest = rest["COMMAND_".Length..];
            }

            if (TryExtractEnvPropertyKey(rest, out var propKey))
            {
                envProperties[propKey] = kvp.Value;
                continue;
            }

            var kebab = rest.Replace('_', '-').ToLowerInvariant();
            if (TryCanonicalizeFlag(kebab, out var canonicalKey))
            {
                envValues[canonicalKey] = kvp.Value;
            }
        }
    }

    private static bool TryExtractEnvPropertyKey(string envSuffix, out string propertyKey)
    {
        ReadOnlySpan<string> envPropPrefixes =
        [
            "CHANGELOG_PROPERTY_",
            "PARAMETER_"
        ];

        foreach (var p in envPropPrefixes)
        {
            if (envSuffix.StartsWith(p, StringComparison.OrdinalIgnoreCase) && envSuffix.Length > p.Length)
            {
                propertyKey = envSuffix[p.Length..];
                return true;
            }
        }

        propertyKey = string.Empty;
        return false;
    }

    private void LoadPropertiesFile(
        string filePath,
        Dictionary<string, string> targetValues,
        Dictionary<string, string> targetProperties)
    {
        string content;
        try
        {
            content = _readAllText(filePath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new ConfigurationException($"Failed to read defaults file '{filePath}': {ex.Message}", ex);
        }

        var parsed = _propertiesParser.Parse(content);
        foreach (var kvp in parsed)
        {
            var key = kvp.Key.Trim();
            if (key.Length == 0)
            {
                continue;
            }

            if (key.StartsWith("liquibase.command.", StringComparison.OrdinalIgnoreCase))
            {
                key = key["liquibase.command.".Length..];
            }
            else if (key.StartsWith("dotschema.command.", StringComparison.OrdinalIgnoreCase))
            {
                key = key["dotschema.command.".Length..];
            }

            if (TryExtractPropertyKey(key, out var propKey))
            {
                targetProperties[propKey] = kvp.Value;
                continue;
            }

            if (TryCanonicalizeFlag(key, out var canonicalKey))
            {
                targetValues[canonicalKey] = kvp.Value;
            }
        }
    }

    private static bool TryExtractPropertyKey(string rawKey, out string propertyKey)
    {
        foreach (var prefix in PropertyPrefixes)
        {
            if (rawKey.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && rawKey.Length > prefix.Length)
            {
                propertyKey = rawKey[prefix.Length..];
                return true;
            }
        }

        propertyKey = string.Empty;
        return false;
    }

    private static string NormalizeKeyToKebab(string rawKey)
    {
        var sb = new StringBuilder(rawKey.Length + 4);
        for (var i = 0; i < rawKey.Length; i++)
        {
            var c = rawKey[i];
            if (c is '_' or '.')
            {
                if (sb.Length > 0 && sb[^1] != '-')
                {
                    sb.Append('-');
                }
            }
            else if (char.IsUpper(c))
            {
                if (i > 0 && sb.Length > 0 && sb[^1] != '-' && char.IsLower(rawKey[i - 1]))
                {
                    sb.Append('-');
                }
                sb.Append(char.ToLowerInvariant(c));
            }
            else
            {
                sb.Append(char.ToLowerInvariant(c));
            }
        }

        return sb.ToString();
    }

    private static void MergeInto(Dictionary<string, string> source, Dictionary<string, string> destination)
    {
        foreach (var kvp in source)
        {
            destination[kvp.Key] = kvp.Value;
        }
    }

    private static string? GetValue(Dictionary<string, string> values, string key)
    {
        return values.TryGetValue(key, out var value) ? value : null;
    }

    private static bool ParseOptionalBool(Dictionary<string, string> values, string key)
    {
        return values.TryGetValue(key, out var raw) && ParseBool(raw, $"--{key}");
    }

    private static bool ParseBool(string raw, string flagName)
    {
        if (bool.TryParse(raw, out var b))
        {
            return b;
        }

        return raw.Trim().ToLowerInvariant() switch
        {
            "1" or "yes" or "y" or "on" => true,
            "0" or "no" or "n" or "off" => false,
            _ => throw new ConfigurationException($"Invalid boolean value '{raw}' for '{flagName}'.")
        };
    }

    private static int? ParseOptionalInt(Dictionary<string, string> values, string key)
    {
        if (!values.TryGetValue(key, out var raw) || string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        if (!int.TryParse(raw.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var result))
        {
            throw new ConfigurationException($"Invalid integer value '{raw}' for '--{key}'.");
        }

        return result;
    }

    private static int? ParseOptionalPositiveInt(Dictionary<string, string> values, string key)
    {
        var parsed = ParseOptionalInt(values, key);
        if (parsed.HasValue && parsed.Value <= 0)
        {
            throw new ConfigurationException($"Option '--{key}' must be a positive integer, got {parsed.Value}.");
        }

        return parsed;
    }

    private static int ParseLockWaitSeconds(Dictionary<string, string> values)
    {
        var seconds = ParseOptionalPositiveInt(values, "lock-wait-time-seconds");
        if (seconds.HasValue)
        {
            return seconds.Value;
        }

        var minutes = ParseOptionalPositiveInt(values, "changelog-lock-wait-time-in-minutes");
        if (minutes.HasValue)
        {
            return checked(minutes.Value * 60);
        }

        return 300;
    }

    private static Dictionary<string, string> ReadSystemEnvironmentVariables()
    {
        var dict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (DictionaryEntry entry in Environment.GetEnvironmentVariables())
        {
            if (entry.Key is string key && entry.Value is string value)
            {
                dict[key] = value;
            }
        }
        return dict;
    }

    private sealed class FallbackPropertiesFileParser : IPropertiesFileParser
    {
        public static readonly FallbackPropertiesFileParser Instance = new();

        public IReadOnlyDictionary<string, string> Parse(string content)
        {
            var result = new Dictionary<string, string>(StringComparer.Ordinal);
            using var reader = new StringReader(content);
            string? line;
            while ((line = reader.ReadLine()) is not null)
            {
                var trimmed = line.Trim();
                if (trimmed.Length == 0 || trimmed.StartsWith('#') || trimmed.StartsWith('!'))
                {
                    continue;
                }

                var sepIndex = trimmed.IndexOfAny(['=', ':']);
                if (sepIndex <= 0)
                {
                    continue;
                }

                var key = trimmed[..sepIndex].Trim();
                var value = trimmed[(sepIndex + 1)..].Trim();
                if (key.Length > 0)
                {
                    result[key] = value;
                }
            }
            return result;
        }
    }
}
