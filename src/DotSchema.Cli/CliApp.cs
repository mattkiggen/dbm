using System.Globalization;
using System.Reflection;
using DotSchema.Core.Abstractions;
using DotSchema.Core.Exceptions;

namespace DotSchema.Cli;

public sealed class CliApp
{
    private readonly Func<IDotSchemaService> _serviceFactory;
    private IDotSchemaService? _service;
    private readonly TextWriter _stdout;
    private readonly TextWriter _stderr;
    private readonly CliArgumentParser _parser;
    private readonly string _workingDirectory;
    private readonly Func<string, bool> _fileExists;
    private readonly Action<string, string> _writeAllText;

    private IDotSchemaService Service => _service ??= _serviceFactory();

    public static string Version { get; } = ResolveVersion();

    public CliApp(
        IDotSchemaService service,
        TextWriter stdout,
        TextWriter stderr,
        IPropertiesFileParser? propertiesParser = null,
        IReadOnlyDictionary<string, string>? environmentVariables = null,
        string? workingDirectory = null,
        Func<string, bool>? fileExists = null,
        Func<string, string>? readAllText = null,
        Action<string, string>? writeAllText = null)
    {
        ArgumentNullException.ThrowIfNull(service);
        _service = service;
        _serviceFactory = () => service;
        _stdout = stdout ?? throw new ArgumentNullException(nameof(stdout));
        _stderr = stderr ?? throw new ArgumentNullException(nameof(stderr));
        _workingDirectory = workingDirectory ?? Directory.GetCurrentDirectory();
        _fileExists = fileExists ?? File.Exists;
        _writeAllText = writeAllText ?? DefaultWriteAllText;
        _parser = new CliArgumentParser(
            propertiesParser,
            environmentVariables,
            _workingDirectory,
            _fileExists,
            readAllText);
    }

    public CliApp(
        Func<IDotSchemaService> serviceFactory,
        TextWriter stdout,
        TextWriter stderr,
        IPropertiesFileParser? propertiesParser = null,
        IReadOnlyDictionary<string, string>? environmentVariables = null,
        string? workingDirectory = null,
        Func<string, bool>? fileExists = null,
        Func<string, string>? readAllText = null,
        Action<string, string>? writeAllText = null)
    {
        _serviceFactory = serviceFactory ?? throw new ArgumentNullException(nameof(serviceFactory));
        _stdout = stdout ?? throw new ArgumentNullException(nameof(stdout));
        _stderr = stderr ?? throw new ArgumentNullException(nameof(stderr));
        _workingDirectory = workingDirectory ?? Directory.GetCurrentDirectory();
        _fileExists = fileExists ?? File.Exists;
        _writeAllText = writeAllText ?? DefaultWriteAllText;
        _parser = new CliArgumentParser(
            propertiesParser,
            environmentVariables,
            _workingDirectory,
            _fileExists,
            readAllText);
    }

    public async Task<int> RunAsync(string[] args, CancellationToken ct = default)
    {
        bool verbose = false;
        try
        {
            var options = _parser.Parse(args);
            verbose = options.Verbose || string.Equals(options.LogLevel, "debug", StringComparison.OrdinalIgnoreCase);

            if (options.ShowVersion)
            {
                await _stdout.WriteLineAsync($"dotschema {Version}").ConfigureAwait(false);
                return 0;
            }

            if (options.ShowHelp || string.IsNullOrEmpty(options.RawCommand))
            {
                if (!string.IsNullOrEmpty(options.RawCommand)
                    && options.CanonicalCommand == CommandCatalog.Help
                    && options.PositionalArgs.Count > 0
                    && CommandCatalog.TryResolve(options.PositionalArgs[0], out var helpCmd)
                    && helpCmd is not null)
                {
                    await _stdout.WriteAsync(CommandCatalog.RenderCommandHelp(helpCmd)).ConfigureAwait(false);
                    return 0;
                }

                if (!string.IsNullOrEmpty(options.CanonicalCommand)
                    && options.CanonicalCommand != CommandCatalog.Help
                    && CommandCatalog.TryResolve(options.CanonicalCommand, out var selfCmd)
                    && selfCmd is not null)
                {
                    await _stdout.WriteAsync(CommandCatalog.RenderCommandHelp(selfCmd)).ConfigureAwait(false);
                    return 0;
                }

                await _stdout.WriteAsync(CommandCatalog.RenderGlobalHelp(Version)).ConfigureAwait(false);
                return 0;
            }

            if (options.CanonicalCommand is null)
            {
                throw new ConfigurationException($"Unknown command '{options.RawCommand}'. Use '--help' to list available commands.");
            }

            return await DispatchAsync(options, ct).ConfigureAwait(false);
        }
        catch (ValidationFailedException ex)
        {
            await _stderr.WriteLineAsync($"Error: {ex.Message}").ConfigureAwait(false);
            if (ex.Errors.Count > 1)
            {
                foreach (var err in ex.Errors)
                {
                    await _stderr.WriteLineAsync($"  - {err}").ConfigureAwait(false);
                }
            }
            return ex.ExitCode;
        }
        catch (DotSchemaException ex)
        {
            await _stderr.WriteLineAsync($"Error: {ex.Message}").ConfigureAwait(false);
            return ex.ExitCode;
        }
        catch (OperationCanceledException)
        {
            await _stderr.WriteLineAsync("Operation cancelled.").ConfigureAwait(false);
            return 130;
        }
        catch (Exception ex)
        {
            await _stderr.WriteLineAsync($"Error: {ex.Message}").ConfigureAwait(false);
            if (verbose)
            {
                await _stderr.WriteLineAsync(ex.ToString()).ConfigureAwait(false);
            }
            return 1;
        }
    }

    private async Task<int> DispatchAsync(CliOptions options, CancellationToken ct)
    {
        var cfg = options.Configuration;
        var format = options.Format;

        var service = options.CanonicalCommand == CommandCatalog.Init ? null! : Service;

        switch (options.CanonicalCommand)
        {
            // ── Update ──────────────────────────────────────────────────────────
            case CommandCatalog.Update:
                return await EmitUpdateAsync(await service.UpdateAsync(new UpdateRequest(cfg), ct).ConfigureAwait(false), cfg.OutputFile, format).ConfigureAwait(false);

            case CommandCatalog.UpdateSql:
                return await EmitSqlAsync(await service.UpdateSqlAsync(new UpdateRequest(cfg), ct).ConfigureAwait(false), cfg.OutputFile, format).ConfigureAwait(false);

            case CommandCatalog.UpdateCount:
                return await EmitUpdateAsync(await service.UpdateCountAsync(new UpdateCountRequest(cfg, RequireCount(options)), ct).ConfigureAwait(false), cfg.OutputFile, format).ConfigureAwait(false);

            case CommandCatalog.UpdateCountSql:
                return await EmitSqlAsync(await service.UpdateCountSqlAsync(new UpdateCountRequest(cfg, RequireCount(options)), ct).ConfigureAwait(false), cfg.OutputFile, format).ConfigureAwait(false);

            case CommandCatalog.UpdateToTag:
                return await EmitUpdateAsync(await service.UpdateToTagAsync(new UpdateToTagRequest(cfg, RequireTag(options)), ct).ConfigureAwait(false), cfg.OutputFile, format).ConfigureAwait(false);

            case CommandCatalog.UpdateToTagSql:
                return await EmitSqlAsync(await service.UpdateToTagSqlAsync(new UpdateToTagRequest(cfg, RequireTag(options)), ct).ConfigureAwait(false), cfg.OutputFile, format).ConfigureAwait(false);

            case CommandCatalog.UpdateTestingRollback:
                return await EmitUpdateAsync(await service.UpdateTestingRollbackAsync(new UpdateRequest(cfg), ct).ConfigureAwait(false), cfg.OutputFile, format).ConfigureAwait(false);

            case CommandCatalog.UpdateOneChangeSet:
            {
                var (id, author, path) = RequireChangeSetCoords(options);
                return await EmitUpdateAsync(await service.UpdateOneChangeSetAsync(new UpdateOneChangeSetRequest(cfg, id, author, path), ct).ConfigureAwait(false), cfg.OutputFile, format).ConfigureAwait(false);
            }

            case CommandCatalog.UpdateOneChangeSetSql:
            {
                var (id, author, path) = RequireChangeSetCoords(options);
                return await EmitSqlAsync(await service.UpdateOneChangeSetSqlAsync(new UpdateOneChangeSetRequest(cfg, id, author, path), ct).ConfigureAwait(false), cfg.OutputFile, format).ConfigureAwait(false);
            }

            // ── Rollback ────────────────────────────────────────────────────────
            case CommandCatalog.Rollback:
                return await EmitRollbackAsync(await service.RollbackAsync(new RollbackToTagRequest(cfg, RequireTag(options)), ct).ConfigureAwait(false), cfg.OutputFile, format).ConfigureAwait(false);

            case CommandCatalog.RollbackSql:
                return await EmitSqlAsync(await service.RollbackSqlAsync(new RollbackToTagRequest(cfg, RequireTag(options)), ct).ConfigureAwait(false), cfg.OutputFile, format).ConfigureAwait(false);

            case CommandCatalog.RollbackCount:
                return await EmitRollbackAsync(await service.RollbackCountAsync(new RollbackCountRequest(cfg, RequireCount(options)), ct).ConfigureAwait(false), cfg.OutputFile, format).ConfigureAwait(false);

            case CommandCatalog.RollbackCountSql:
                return await EmitSqlAsync(await service.RollbackCountSqlAsync(new RollbackCountRequest(cfg, RequireCount(options)), ct).ConfigureAwait(false), cfg.OutputFile, format).ConfigureAwait(false);

            case CommandCatalog.RollbackToDate:
                return await EmitRollbackAsync(await service.RollbackToDateAsync(new RollbackToDateRequest(cfg, RequireDate(options)), ct).ConfigureAwait(false), cfg.OutputFile, format).ConfigureAwait(false);

            case CommandCatalog.RollbackToDateSql:
                return await EmitSqlAsync(await service.RollbackToDateSqlAsync(new RollbackToDateRequest(cfg, RequireDate(options)), ct).ConfigureAwait(false), cfg.OutputFile, format).ConfigureAwait(false);

            case CommandCatalog.RollbackOneChangeSet:
            {
                var (id, author, path) = RequireChangeSetCoords(options);
                return await EmitRollbackAsync(await service.RollbackOneChangeSetAsync(new RollbackOneChangeSetRequest(cfg, id, author, path, options.Force), ct).ConfigureAwait(false), cfg.OutputFile, format).ConfigureAwait(false);
            }

            case CommandCatalog.RollbackOneChangeSetSql:
            {
                var (id, author, path) = RequireChangeSetCoords(options);
                return await EmitSqlAsync(await service.RollbackOneChangeSetSqlAsync(new RollbackOneChangeSetRequest(cfg, id, author, path, options.Force), ct).ConfigureAwait(false), cfg.OutputFile, format).ConfigureAwait(false);
            }

            case CommandCatalog.RollbackOneUpdate:
                return await EmitRollbackAsync(await service.RollbackOneUpdateAsync(new RollbackOneUpdateRequest(cfg, options.DeploymentId, options.Force), ct).ConfigureAwait(false), cfg.OutputFile, format).ConfigureAwait(false);

            case CommandCatalog.RollbackOneUpdateSql:
                return await EmitSqlAsync(await service.RollbackOneUpdateSqlAsync(new RollbackOneUpdateRequest(cfg, options.DeploymentId, options.Force), ct).ConfigureAwait(false), cfg.OutputFile, format).ConfigureAwait(false);

            case CommandCatalog.FutureRollbackSql:
                return await EmitSqlAsync(await service.FutureRollbackSqlAsync(new FutureRollbackRequest(cfg), ct).ConfigureAwait(false), cfg.OutputFile, format).ConfigureAwait(false);

            case CommandCatalog.FutureRollbackCountSql:
                return await EmitSqlAsync(await service.FutureRollbackCountSqlAsync(new FutureRollbackCountRequest(cfg, RequireCount(options)), ct).ConfigureAwait(false), cfg.OutputFile, format).ConfigureAwait(false);

            case CommandCatalog.FutureRollbackFromTagSql:
                return await EmitSqlAsync(await service.FutureRollbackFromTagSqlAsync(new FutureRollbackFromTagRequest(cfg, RequireTag(options)), ct).ConfigureAwait(false), cfg.OutputFile, format).ConfigureAwait(false);

            // ── Status / Sync / Validate ────────────────────────────────────────
            case CommandCatalog.Status:
            {
                var res = await service.StatusAsync(new StatusRequest(cfg, options.Verbose), ct).ConfigureAwait(false);
                await WriteOutputAsync(OutputFormatter.FormatStatusResult(res, format, options.Verbose), cfg.OutputFile).ConfigureAwait(false);
                return 0;
            }

            case CommandCatalog.UnexpectedChangeSets:
            {
                var res = await service.UnexpectedChangeSetsAsync(new StatusRequest(cfg, options.Verbose), ct).ConfigureAwait(false);
                await WriteOutputAsync(OutputFormatter.FormatUnexpectedChangeSets(res, format, options.Verbose), cfg.OutputFile).ConfigureAwait(false);
                return 0;
            }

            case CommandCatalog.Validate:
            {
                var res = await service.ValidateAsync(cfg, ct).ConfigureAwait(false);
                await WriteOutputAsync(OutputFormatter.FormatValidationResult(res, format), cfg.OutputFile).ConfigureAwait(false);
                return res.IsValid ? 0 : 1;
            }

            case CommandCatalog.History:
            {
                var res = await service.HistoryAsync(cfg, ct).ConfigureAwait(false);
                await WriteOutputAsync(OutputFormatter.FormatHistory(res, format), cfg.OutputFile).ConfigureAwait(false);
                return 0;
            }

            case CommandCatalog.ChangeLogSync:
                return await EmitUpdateAsync(await service.ChangeLogSyncAsync(new UpdateRequest(cfg), ct).ConfigureAwait(false), cfg.OutputFile, format).ConfigureAwait(false);

            case CommandCatalog.ChangeLogSyncSql:
                return await EmitSqlAsync(await service.ChangeLogSyncSqlAsync(new UpdateRequest(cfg), ct).ConfigureAwait(false), cfg.OutputFile, format).ConfigureAwait(false);

            case CommandCatalog.ChangeLogSyncCount:
                return await EmitUpdateAsync(await service.ChangeLogSyncCountAsync(new UpdateCountRequest(cfg, RequireCount(options)), ct).ConfigureAwait(false), cfg.OutputFile, format).ConfigureAwait(false);

            case CommandCatalog.ChangeLogSyncCountSql:
                return await EmitSqlAsync(await service.ChangeLogSyncCountSqlAsync(new UpdateCountRequest(cfg, RequireCount(options)), ct).ConfigureAwait(false), cfg.OutputFile, format).ConfigureAwait(false);

            case CommandCatalog.ChangeLogSyncToTag:
                return await EmitUpdateAsync(await service.ChangeLogSyncToTagAsync(new UpdateToTagRequest(cfg, RequireTag(options)), ct).ConfigureAwait(false), cfg.OutputFile, format).ConfigureAwait(false);

            case CommandCatalog.ChangeLogSyncToTagSql:
                return await EmitSqlAsync(await service.ChangeLogSyncToTagSqlAsync(new UpdateToTagRequest(cfg, RequireTag(options)), ct).ConfigureAwait(false), cfg.OutputFile, format).ConfigureAwait(false);

            case CommandCatalog.MarkNextChangeSetRan:
                return await EmitUpdateAsync(await service.MarkNextChangeSetRanAsync(cfg, ct).ConfigureAwait(false), cfg.OutputFile, format).ConfigureAwait(false);

            case CommandCatalog.MarkNextChangeSetRanSql:
                return await EmitSqlAsync(await service.MarkNextChangeSetRanSqlAsync(cfg, ct).ConfigureAwait(false), cfg.OutputFile, format).ConfigureAwait(false);

            case CommandCatalog.CalculateChecksum:
            {
                var identifier = RequireChangeSetIdentifier(options);
                var res = await service.CalculateChecksumAsync(new CalculateChecksumRequest(cfg, identifier), ct).ConfigureAwait(false);
                await WriteOutputAsync(OutputFormatter.FormatCalculateChecksum(res, format), cfg.OutputFile).ConfigureAwait(false);
                return 0;
            }

            case CommandCatalog.ClearChecksums:
                return await EmitOperationAsync(await service.ClearChecksumsAsync(cfg, ct).ConfigureAwait(false), cfg.OutputFile, format).ConfigureAwait(false);

            case CommandCatalog.Tag:
                return await EmitOperationAsync(await service.TagAsync(new TagRequest(cfg, RequireTag(options)), ct).ConfigureAwait(false), cfg.OutputFile, format).ConfigureAwait(false);

            case CommandCatalog.TagExists:
            {
                var res = await service.TagExistsAsync(new TagRequest(cfg, RequireTag(options)), ct).ConfigureAwait(false);
                await WriteOutputAsync(OutputFormatter.FormatTagExists(res, format), cfg.OutputFile).ConfigureAwait(false);
                return 0;
            }

            // ── Locks ───────────────────────────────────────────────────────────
            case CommandCatalog.ListLocks:
            {
                var res = await service.ListLocksAsync(cfg, ct).ConfigureAwait(false);
                await WriteOutputAsync(OutputFormatter.FormatLocks(res, format), cfg.OutputFile).ConfigureAwait(false);
                return 0;
            }

            case CommandCatalog.ReleaseLocks:
                return await EmitOperationAsync(await service.ReleaseLocksAsync(cfg, ct).ConfigureAwait(false), cfg.OutputFile, format).ConfigureAwait(false);

            // ── Snapshot & Diff ─────────────────────────────────────────────────
            case CommandCatalog.Snapshot:
            {
                var res = await service.SnapshotAsync(new SnapshotRequest(cfg, format ?? "json", options.Schemas), ct).ConfigureAwait(false);
                await WriteOutputAsync(OutputFormatter.FormatSnapshot(res, format), cfg.OutputFile).ConfigureAwait(false);
                return 0;
            }

            case CommandCatalog.SnapshotReference:
            {
                var res = await service.SnapshotReferenceAsync(new SnapshotRequest(cfg, format ?? "json", options.Schemas), ct).ConfigureAwait(false);
                await WriteOutputAsync(OutputFormatter.FormatSnapshot(res, format), cfg.OutputFile).ConfigureAwait(false);
                return 0;
            }

            case CommandCatalog.Diff:
            {
                var res = await service.DiffAsync(new DiffRequest(cfg, options.DiffTypes, format ?? "text"), ct).ConfigureAwait(false);
                await WriteOutputAsync(OutputFormatter.FormatDiff(res, format), cfg.OutputFile).ConfigureAwait(false);
                return 0;
            }

            case CommandCatalog.DiffChangeLog:
            {
                var outputFile = cfg.OutputFile ?? cfg.ChangeLogFile
                    ?? throw new ConfigurationException("Command 'diff-changelog' requires '--changelog-file' or '--output-file'.");
                var res = await service.DiffChangeLogAsync(new DiffChangeLogRequest(cfg, outputFile, options.DiffTypes, options.Author), ct).ConfigureAwait(false);
                await _stdout.WriteAsync(OutputFormatter.FormatChangeLogGeneration(res, format)).ConfigureAwait(false);
                return 0;
            }

            case CommandCatalog.GenerateChangeLog:
            {
                var outputFile = cfg.OutputFile ?? cfg.ChangeLogFile
                    ?? throw new ConfigurationException("Command 'generate-changelog' requires '--changelog-file' or '--output-file'.");
                var res = await service.GenerateChangeLogAsync(new GenerateChangeLogRequest(cfg, outputFile, options.DiffTypes, options.Author), ct).ConfigureAwait(false);
                await _stdout.WriteAsync(OutputFormatter.FormatChangeLogGeneration(res, format)).ConfigureAwait(false);
                return 0;
            }

            // ── Utility ─────────────────────────────────────────────────────────
            case CommandCatalog.DropAll:
                return await EmitOperationAsync(await service.DropAllAsync(new DropAllRequest(cfg, options.Schemas), ct).ConfigureAwait(false), cfg.OutputFile, format).ConfigureAwait(false);

            case CommandCatalog.ExecuteSql:
            {
                if (string.IsNullOrWhiteSpace(options.Sql) && string.IsNullOrWhiteSpace(options.SqlFile))
                {
                    throw new ConfigurationException("Command 'execute-sql' requires '--sql' or '--sql-file'.");
                }
                var res = await service.ExecuteSqlAsync(new ExecuteSqlRequest(cfg, options.Sql, options.SqlFile, options.Delimiter), ct).ConfigureAwait(false);
                await WriteOutputAsync(OutputFormatter.FormatExecuteSql(res, format), cfg.OutputFile).ConfigureAwait(false);
                return res.Success ? 0 : 1;
            }

            case CommandCatalog.DbDoc:
            {
                var outDir = options.OutputDirectory
                    ?? (options.PositionalArgs.Count > 0 ? options.PositionalArgs[0] : null)
                    ?? throw new ConfigurationException("Command 'db-doc' requires '--output-directory'.");
                var res = await service.DbDocAsync(new DbDocRequest(cfg, outDir), ct).ConfigureAwait(false);
                await _stdout.WriteAsync(OutputFormatter.FormatDbDoc(res, format)).ConfigureAwait(false);
                return 0;
            }

            case CommandCatalog.Checks:
            {
                if (string.Equals(options.SubCommand, "show", StringComparison.OrdinalIgnoreCase))
                {
                    var showRes = await service.ChecksShowAsync(ct).ConfigureAwait(false);
                    await WriteOutputAsync(OutputFormatter.FormatChecksList(showRes, format), cfg.OutputFile).ConfigureAwait(false);
                    return 0;
                }

                var checksCfg = WithChecksSettingsFile(cfg, options.ChecksSettingsFile);
                var runRes = await service.ChecksRunAsync(new ChecksRunRequest(checksCfg, options.ChecksScope, format ?? "text"), ct).ConfigureAwait(false);
                await WriteOutputAsync(OutputFormatter.FormatChecksRun(runRes, format), cfg.OutputFile).ConfigureAwait(false);
                return runRes.Passed ? 0 : 1;
            }

            case CommandCatalog.ChecksRun:
            {
                var checksCfg = WithChecksSettingsFile(cfg, options.ChecksSettingsFile);
                var runRes = await service.ChecksRunAsync(new ChecksRunRequest(checksCfg, options.ChecksScope, format ?? "text"), ct).ConfigureAwait(false);
                await WriteOutputAsync(OutputFormatter.FormatChecksRun(runRes, format), cfg.OutputFile).ConfigureAwait(false);
                return runRes.Passed ? 0 : 1;
            }

            case CommandCatalog.ChecksShow:
            {
                var showRes = await service.ChecksShowAsync(ct).ConfigureAwait(false);
                await WriteOutputAsync(OutputFormatter.FormatChecksList(showRes, format), cfg.OutputFile).ConfigureAwait(false);
                return 0;
            }

            case CommandCatalog.Flow:
            {
                var flowFile = options.FlowFile
                    ?? (options.PositionalArgs.Count > 0 ? options.PositionalArgs[0] : null)
                    ?? "dotschema.flowfile.yaml";

                if (string.Equals(options.SubCommand, "validate", StringComparison.OrdinalIgnoreCase))
                {
                    var valRes = await service.FlowValidateAsync(new FlowRequest(cfg, flowFile), ct).ConfigureAwait(false);
                    await WriteOutputAsync(OutputFormatter.FormatValidationResult(valRes, format), cfg.OutputFile).ConfigureAwait(false);
                    return valRes.IsValid ? 0 : 1;
                }

                var flowRes = await service.FlowAsync(new FlowRequest(cfg, flowFile), ct).ConfigureAwait(false);
                await WriteOutputAsync(OutputFormatter.FormatFlowResult(flowRes, format), cfg.OutputFile).ConfigureAwait(false);
                return flowRes.Success ? 0 : 1;
            }

            case CommandCatalog.FlowValidate:
            {
                var flowFile = options.FlowFile
                    ?? (options.PositionalArgs.Count > 0 ? options.PositionalArgs[0] : null)
                    ?? "dotschema.flowfile.yaml";
                var valRes = await service.FlowValidateAsync(new FlowRequest(cfg, flowFile), ct).ConfigureAwait(false);
                await WriteOutputAsync(OutputFormatter.FormatValidationResult(valRes, format), cfg.OutputFile).ConfigureAwait(false);
                return valRes.IsValid ? 0 : 1;
            }

            case CommandCatalog.ConvertChangeLog:
            {
                var src = options.SourceChangeLogFile
                    ?? cfg.ChangeLogFile
                    ?? (options.PositionalArgs.Count > 0 ? options.PositionalArgs[0] : null)
                    ?? throw new ConfigurationException("Command 'convert-changelog' requires '--source-changelog-file' or '--changelog-file'.");

                var dst = options.TargetChangeLogFile
                    ?? cfg.OutputFile
                    ?? (options.PositionalArgs.Count > 1 ? options.PositionalArgs[1] : null)
                    ?? throw new ConfigurationException("Command 'convert-changelog' requires '--target-changelog-file' or '--output-file'.");

                var targetFormat = options.TargetFormat ?? options.Format;
                var res = await service.ConvertChangeLogAsync(new ConvertChangeLogRequest(cfg, src, dst, targetFormat), ct).ConfigureAwait(false);
                await _stdout.WriteAsync(OutputFormatter.FormatChangeLogGeneration(res, format)).ConfigureAwait(false);
                return 0;
            }

            case CommandCatalog.Init:
                return await ExecuteInitAsync(options).ConfigureAwait(false);

            default:
                throw new ConfigurationException($"Unknown command '{options.RawCommand}'. Use '--help' to list available commands.");
        }
    }

    private async Task<int> EmitUpdateAsync(UpdateResult result, string? outputFile, string? format)
    {
        await WriteOutputAsync(OutputFormatter.FormatUpdateResult(result, format), outputFile).ConfigureAwait(false);
        return result.Success ? 0 : 1;
    }

    private async Task<int> EmitRollbackAsync(RollbackResult result, string? outputFile, string? format)
    {
        await WriteOutputAsync(OutputFormatter.FormatRollbackResult(result, format), outputFile).ConfigureAwait(false);
        return result.Success ? 0 : 1;
    }

    private async Task<int> EmitSqlAsync(SqlOutputResult result, string? outputFile, string? format)
    {
        await WriteOutputAsync(OutputFormatter.FormatSqlOutput(result, format), outputFile).ConfigureAwait(false);
        return 0;
    }

    private async Task<int> EmitOperationAsync(OperationResult result, string? outputFile, string? format)
    {
        await WriteOutputAsync(OutputFormatter.FormatOperationResult(result, format), outputFile).ConfigureAwait(false);
        return result.Success ? 0 : 1;
    }

    private async Task WriteOutputAsync(string content, string? outputFile)
    {
        if (!string.IsNullOrWhiteSpace(outputFile))
        {
            _writeAllText(outputFile, content);
            await _stdout.WriteLineAsync($"Output written to '{outputFile}'.").ConfigureAwait(false);
            return;
        }

        await _stdout.WriteAsync(content).ConfigureAwait(false);
        if (content.Length > 0 && !content.EndsWith('\n'))
        {
            await _stdout.WriteLineAsync().ConfigureAwait(false);
        }
    }

    private async Task<int> ExecuteInitAsync(CliOptions options)
    {
        var dir = options.ProjectDir
            ?? (options.PositionalArgs.Count > 0 ? options.PositionalArgs[0] : _workingDirectory);

        var propsPath = Path.Combine(dir, "dotschema.properties");
        var changelogPath = Path.Combine(dir, "changelog.xml");

        if (!options.Force && (_fileExists(propsPath) || _fileExists(changelogPath)))
        {
            throw new ConfigurationException(
                $"Project files already exist in '{dir}'. Re-run with '--force' to overwrite.");
        }

        const string defaultProperties = """
            # DotSchema configuration
            changelog-file=changelog.xml
            # url=sqlite:./app.db
            # username=
            # password=
            """;

        const string defaultChangelog = """
            <?xml version="1.0" encoding="UTF-8"?>
            <databaseChangeLog
                xmlns="http://www.liquibase.org/xml/ns/dbchangelog"
                xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance"
                xsi:schemaLocation="http://www.liquibase.org/xml/ns/dbchangelog
                    http://www.liquibase.org/xml/ns/dbchangelog/dbchangelog-latest.xsd">

                <changeSet id="1" author="dotschema">
                    <comment>Initial changeset</comment>
                </changeSet>

            </databaseChangeLog>
            """;

        _writeAllText(propsPath, defaultProperties + Environment.NewLine);
        _writeAllText(changelogPath, defaultChangelog + Environment.NewLine);

        await _stdout.WriteLineAsync($"Initialized DotSchema project in '{dir}'.").ConfigureAwait(false);
        await _stdout.WriteLineAsync($"  Created: {propsPath}").ConfigureAwait(false);
        await _stdout.WriteLineAsync($"  Created: {changelogPath}").ConfigureAwait(false);
        return 0;
    }

    private static DotSchemaConfiguration WithChecksSettingsFile(DotSchemaConfiguration cfg, string? checksSettingsFile)
    {
        if (string.IsNullOrWhiteSpace(checksSettingsFile))
        {
            return cfg;
        }

        var props = new Dictionary<string, string>(cfg.ChangeLogProperties, StringComparer.Ordinal)
        {
            ["checks-settings-file"] = checksSettingsFile
        };
        return cfg with { ChangeLogProperties = props };
    }

    private static int RequireCount(CliOptions options)
    {
        if (options.Count.HasValue)
        {
            if (options.Count.Value <= 0)
            {
                throw new ConfigurationException($"Option '--count' must be a positive integer, got {options.Count.Value}.");
            }
            return options.Count.Value;
        }

        if (options.PositionalArgs.Count > 0
            && int.TryParse(options.PositionalArgs[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed)
            && parsed > 0)
        {
            return parsed;
        }

        throw new ConfigurationException($"Command '{options.CanonicalCommand}' requires a positive '--count' value.");
    }

    private static string RequireTag(CliOptions options)
    {
        if (!string.IsNullOrWhiteSpace(options.Tag))
        {
            return options.Tag;
        }

        if (options.PositionalArgs.Count > 0 && !string.IsNullOrWhiteSpace(options.PositionalArgs[0]))
        {
            return options.PositionalArgs[0];
        }

        throw new ConfigurationException($"Command '{options.CanonicalCommand}' requires '--tag'.");
    }

    private static DateTimeOffset RequireDate(CliOptions options)
    {
        var raw = !string.IsNullOrWhiteSpace(options.Date)
            ? options.Date
            : (options.PositionalArgs.Count > 0 ? options.PositionalArgs[0] : null);

        if (string.IsNullOrWhiteSpace(raw))
        {
            throw new ConfigurationException($"Command '{options.CanonicalCommand}' requires '--date'.");
        }

        if (DateTimeOffset.TryParse(raw, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var dto))
        {
            return dto;
        }

        throw new ConfigurationException($"Invalid date value '{raw}' for '--date'. Use ISO-8601 format (e.g. 2026-01-15T12:00:00Z).");
    }

    private static (string Id, string Author, string? Path) RequireChangeSetCoords(CliOptions options)
    {
        if (string.IsNullOrWhiteSpace(options.ChangeSetId))
        {
            throw new ConfigurationException($"Command '{options.CanonicalCommand}' requires '--changeset-id'.");
        }

        if (string.IsNullOrWhiteSpace(options.ChangeSetAuthor))
        {
            throw new ConfigurationException($"Command '{options.CanonicalCommand}' requires '--changeset-author'.");
        }

        return (options.ChangeSetId, options.ChangeSetAuthor, options.ChangeSetPath);
    }

    private static string RequireChangeSetIdentifier(CliOptions options)
    {
        if (!string.IsNullOrWhiteSpace(options.ChangeSetIdentifier))
        {
            return options.ChangeSetIdentifier;
        }

        if (!string.IsNullOrWhiteSpace(options.ChangeSetId) && !string.IsNullOrWhiteSpace(options.ChangeSetAuthor))
        {
            var path = options.ChangeSetPath ?? options.Configuration.ChangeLogFile ?? string.Empty;
            return $"{path}::{options.ChangeSetId}::{options.ChangeSetAuthor}";
        }

        if (options.PositionalArgs.Count > 0 && !string.IsNullOrWhiteSpace(options.PositionalArgs[0]))
        {
            return options.PositionalArgs[0];
        }

        throw new ConfigurationException(
            "Command 'calculate-checksum' requires '--changeset-identifier' (or '--changeset-id' and '--changeset-author').");
    }

    private static void DefaultWriteAllText(string path, string content)
    {
        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }
        File.WriteAllText(path, content);
    }

    private static string ResolveVersion()
    {
        var info = typeof(CliApp).Assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (!string.IsNullOrWhiteSpace(info))
        {
            var plus = info.IndexOf('+');
            return plus > 0 ? info[..plus] : info;
        }

        return typeof(CliApp).Assembly.GetName().Version?.ToString() ?? "0.1.0";
    }
}
