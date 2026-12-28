using System.Text.Json;
using DotSchema.Core.Abstractions;
using DotSchema.Core.Exceptions;
using DotSchema.Core.Serialization;
using Xunit;

namespace DotSchema.Cli.Tests;

public sealed class CliAppTests
{
    private static (CliApp App, FakeDotSchemaService Service, StringWriter StdOut, StringWriter StdErr, Dictionary<string, string> Written)
        CreateHarness(Dictionary<string, string>? existingFiles = null)
    {
        var service = new FakeDotSchemaService();
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        var files = existingFiles ?? new Dictionary<string, string>(StringComparer.Ordinal);
        var written = new Dictionary<string, string>(StringComparer.Ordinal);

        var app = new CliApp(
            service,
            stdout,
            stderr,
            environmentVariables: new Dictionary<string, string>(),
            workingDirectory: "/work",
            fileExists: p => files.ContainsKey(p) || written.ContainsKey(p),
            readAllText: p => files.TryGetValue(p, out var v) ? v : written[p],
            writeAllText: (p, c) => written[p] = c);

        return (app, service, stdout, stderr, written);
    }

    [Theory]
    [InlineData("--help")]
    [InlineData("-h")]
    [InlineData("help")]
    public async Task Help_Returns_Zero_And_Prints_Usage(string arg)
    {
        var (app, service, stdout, stderr, _) = CreateHarness();
        var code = await app.RunAsync([arg]);

        Assert.Equal(0, code);
        Assert.Contains("Usage:", stdout.ToString());
        Assert.Contains("update-sql", stdout.ToString());
        Assert.Equal(string.Empty, stderr.ToString());
        Assert.Null(service.LastMethod);
    }

    [Fact]
    public async Task NoArgs_Prints_Global_Help_And_Returns_Zero()
    {
        var (app, _, stdout, _, _) = CreateHarness();
        var code = await app.RunAsync([]);

        Assert.Equal(0, code);
        Assert.Contains("DotSchema", stdout.ToString());
    }

    [Fact]
    public async Task Command_Specific_Help_Works()
    {
        var (app, _, stdout, _, _) = CreateHarness();
        var code1 = await app.RunAsync(["help", "diffChangeLog"]);
        Assert.Equal(0, code1);
        Assert.Contains("diff-changelog", stdout.ToString());

        stdout.GetStringBuilder().Clear();
        var code2 = await app.RunAsync(["update-count", "--help"]);
        Assert.Equal(0, code2);
        Assert.Contains("update-count", stdout.ToString());
    }

    [Theory]
    [InlineData("--version")]
    [InlineData("-v")]
    [InlineData("version")]
    public async Task Version_Returns_Zero(string arg)
    {
        var (app, _, stdout, _, _) = CreateHarness();
        var code = await app.RunAsync([arg]);

        Assert.Equal(0, code);
        Assert.StartsWith("dotschema ", stdout.ToString());
    }

    [Fact]
    public async Task Unknown_Command_Returns_One_With_Stderr()
    {
        var (app, _, _, stderr, _) = CreateHarness();
        var code = await app.RunAsync(["does-not-exist"]);

        Assert.Equal(1, code);
        Assert.Contains("Unknown command", stderr.ToString());
    }

    [Theory]
    [InlineData("update", nameof(IDotSchemaService.UpdateAsync))]
    [InlineData("update-sql", nameof(IDotSchemaService.UpdateSqlAsync))]
    [InlineData("updateSQL", nameof(IDotSchemaService.UpdateSqlAsync))]
    [InlineData("update-testing-rollback", nameof(IDotSchemaService.UpdateTestingRollbackAsync))]
    [InlineData("updateTestingRollback", nameof(IDotSchemaService.UpdateTestingRollbackAsync))]
    [InlineData("future-rollback-sql", nameof(IDotSchemaService.FutureRollbackSqlAsync))]
    [InlineData("futureRollbackSQL", nameof(IDotSchemaService.FutureRollbackSqlAsync))]
    [InlineData("status", nameof(IDotSchemaService.StatusAsync))]
    [InlineData("unexpected-changesets", nameof(IDotSchemaService.UnexpectedChangeSetsAsync))]
    [InlineData("unexpectedChangeSets", nameof(IDotSchemaService.UnexpectedChangeSetsAsync))]
    [InlineData("validate", nameof(IDotSchemaService.ValidateAsync))]
    [InlineData("history", nameof(IDotSchemaService.HistoryAsync))]
    [InlineData("changelog-sync", nameof(IDotSchemaService.ChangeLogSyncAsync))]
    [InlineData("changeLogSync", nameof(IDotSchemaService.ChangeLogSyncAsync))]
    [InlineData("changelog-sync-sql", nameof(IDotSchemaService.ChangeLogSyncSqlAsync))]
    [InlineData("changeLogSyncSQL", nameof(IDotSchemaService.ChangeLogSyncSqlAsync))]
    [InlineData("mark-next-changeset-ran", nameof(IDotSchemaService.MarkNextChangeSetRanAsync))]
    [InlineData("markNextChangeSetRan", nameof(IDotSchemaService.MarkNextChangeSetRanAsync))]
    [InlineData("mark-next-changeset-ran-sql", nameof(IDotSchemaService.MarkNextChangeSetRanSqlAsync))]
    [InlineData("markNextChangeSetRanSQL", nameof(IDotSchemaService.MarkNextChangeSetRanSqlAsync))]
    [InlineData("clear-checksums", nameof(IDotSchemaService.ClearChecksumsAsync))]
    [InlineData("clearCheckSums", nameof(IDotSchemaService.ClearChecksumsAsync))]
    [InlineData("list-locks", nameof(IDotSchemaService.ListLocksAsync))]
    [InlineData("listLocks", nameof(IDotSchemaService.ListLocksAsync))]
    [InlineData("release-locks", nameof(IDotSchemaService.ReleaseLocksAsync))]
    [InlineData("releaseLocks", nameof(IDotSchemaService.ReleaseLocksAsync))]
    [InlineData("snapshot", nameof(IDotSchemaService.SnapshotAsync))]
    [InlineData("snapshot-reference", nameof(IDotSchemaService.SnapshotReferenceAsync))]
    [InlineData("snapshotReference", nameof(IDotSchemaService.SnapshotReferenceAsync))]
    [InlineData("diff", nameof(IDotSchemaService.DiffAsync))]
    [InlineData("drop-all", nameof(IDotSchemaService.DropAllAsync))]
    [InlineData("dropAll", nameof(IDotSchemaService.DropAllAsync))]
    [InlineData("checks-show", nameof(IDotSchemaService.ChecksShowAsync))]
    [InlineData("checksShow", nameof(IDotSchemaService.ChecksShowAsync))]
    [InlineData("checks-run", nameof(IDotSchemaService.ChecksRunAsync))]
    [InlineData("checksRun", nameof(IDotSchemaService.ChecksRunAsync))]
    [InlineData("rollback-one-update", nameof(IDotSchemaService.RollbackOneUpdateAsync))]
    [InlineData("rollbackOneUpdate", nameof(IDotSchemaService.RollbackOneUpdateAsync))]
    [InlineData("rollback-one-update-sql", nameof(IDotSchemaService.RollbackOneUpdateSqlAsync))]
    [InlineData("rollbackOneUpdateSQL", nameof(IDotSchemaService.RollbackOneUpdateSqlAsync))]
    [InlineData("flow", nameof(IDotSchemaService.FlowAsync))]
    [InlineData("flow-validate", nameof(IDotSchemaService.FlowValidateAsync))]
    [InlineData("flowValidate", nameof(IDotSchemaService.FlowValidateAsync))]
    public async Task Dispatches_Simple_Commands_And_Aliases(string command, string expectedMethod)
    {
        var (app, service, _, stderr, _) = CreateHarness();
        var code = await app.RunAsync([command, "--url=sqlite:test.db", "--changelog-file=db.xml"]);

        Assert.Equal(0, code);
        Assert.Equal(string.Empty, stderr.ToString());
        Assert.Equal(expectedMethod, service.LastMethod);
    }

    [Fact]
    public async Task Dispatches_Count_Tag_Date_And_ChangeSet_Commands()
    {
        var (app, service, _, _, _) = CreateHarness();

        Assert.Equal(0, await app.RunAsync(["updateCount", "--count=3"]));
        Assert.Equal(nameof(IDotSchemaService.UpdateCountAsync), service.LastMethod);
        Assert.Equal(3, Assert.IsType<UpdateCountRequest>(service.LastRequest).Count);

        Assert.Equal(0, await app.RunAsync(["update-count-sql", "2"]));
        Assert.Equal(nameof(IDotSchemaService.UpdateCountSqlAsync), service.LastMethod);
        Assert.Equal(2, Assert.IsType<UpdateCountRequest>(service.LastRequest).Count);

        Assert.Equal(0, await app.RunAsync(["updateToTag", "--tag=v1.0"]));
        Assert.Equal(nameof(IDotSchemaService.UpdateToTagAsync), service.LastMethod);
        Assert.Equal("v1.0", Assert.IsType<UpdateToTagRequest>(service.LastRequest).Tag);

        Assert.Equal(0, await app.RunAsync(["update-to-tag-sql", "v1.1"]));
        Assert.Equal(nameof(IDotSchemaService.UpdateToTagSqlAsync), service.LastMethod);

        Assert.Equal(0, await app.RunAsync(["updateOneChangeSet", "--changeset-id=1", "--changeset-author=alice", "--changeset-path=a.xml"]));
        var uoc = Assert.IsType<UpdateOneChangeSetRequest>(service.LastRequest);
        Assert.Equal(("1", "alice", "a.xml"), (uoc.ChangeSetId, uoc.ChangeSetAuthor, uoc.ChangeSetPath));

        Assert.Equal(0, await app.RunAsync(["update-one-changeset-sql", "--changeset-id=1", "--changeset-author=alice"]));
        Assert.Equal(nameof(IDotSchemaService.UpdateOneChangeSetSqlAsync), service.LastMethod);

        Assert.Equal(0, await app.RunAsync(["rollback", "--tag=v1.0"]));
        Assert.Equal(nameof(IDotSchemaService.RollbackAsync), service.LastMethod);

        Assert.Equal(0, await app.RunAsync(["rollbackSQL", "--tag=v1.0"]));
        Assert.Equal(nameof(IDotSchemaService.RollbackSqlAsync), service.LastMethod);

        Assert.Equal(0, await app.RunAsync(["rollbackCount", "--count=2"]));
        Assert.Equal(nameof(IDotSchemaService.RollbackCountAsync), service.LastMethod);

        Assert.Equal(0, await app.RunAsync(["rollbackCountSQL", "--count=2"]));
        Assert.Equal(nameof(IDotSchemaService.RollbackCountSqlAsync), service.LastMethod);

        Assert.Equal(0, await app.RunAsync(["rollbackToDate", "--date=2026-01-15T10:30:00Z"]));
        var rtd = Assert.IsType<RollbackToDateRequest>(service.LastRequest);
        Assert.Equal(new DateTimeOffset(2026, 1, 15, 10, 30, 0, TimeSpan.Zero), rtd.Date);

        Assert.Equal(0, await app.RunAsync(["rollback-to-date-sql", "--date=2026-01-15T10:30:00Z"]));
        Assert.Equal(nameof(IDotSchemaService.RollbackToDateSqlAsync), service.LastMethod);

        Assert.Equal(0, await app.RunAsync(["rollbackOneChangeSet", "--changeset-id=5", "--changeset-author=bob", "--force"]));
        var roc = Assert.IsType<RollbackOneChangeSetRequest>(service.LastRequest);
        Assert.True(roc.Force);
        Assert.Equal("5", roc.ChangeSetId);

        Assert.Equal(0, await app.RunAsync(["rollbackOneChangeSetSQL", "--changeset-id=5", "--changeset-author=bob"]));
        Assert.Equal(nameof(IDotSchemaService.RollbackOneChangeSetSqlAsync), service.LastMethod);

        Assert.Equal(0, await app.RunAsync(["future-rollback-count-sql", "--count=4"]));
        Assert.Equal(4, Assert.IsType<FutureRollbackCountRequest>(service.LastRequest).Count);

        Assert.Equal(0, await app.RunAsync(["future-rollback-from-tag-sql", "--tag=v2.0"]));
        Assert.Equal("v2.0", Assert.IsType<FutureRollbackFromTagRequest>(service.LastRequest).Tag);

        Assert.Equal(0, await app.RunAsync(["changeLogSyncCount", "--count=3"]));
        Assert.Equal(nameof(IDotSchemaService.ChangeLogSyncCountAsync), service.LastMethod);

        Assert.Equal(0, await app.RunAsync(["changeLogSyncCountSQL", "--count=3"]));
        Assert.Equal(nameof(IDotSchemaService.ChangeLogSyncCountSqlAsync), service.LastMethod);

        Assert.Equal(0, await app.RunAsync(["changeLogSyncToTag", "--tag=v3.0"]));
        Assert.Equal(nameof(IDotSchemaService.ChangeLogSyncToTagAsync), service.LastMethod);

        Assert.Equal(0, await app.RunAsync(["changeLogSyncToTagSQL", "--tag=v3.0"]));
        Assert.Equal(nameof(IDotSchemaService.ChangeLogSyncToTagSqlAsync), service.LastMethod);

        Assert.Equal(0, await app.RunAsync(["calculateCheckSum", "--changeset-identifier=db.xml::1::alice"]));
        Assert.Equal("db.xml::1::alice", Assert.IsType<CalculateChecksumRequest>(service.LastRequest).ChangeSetIdentifier);

        Assert.Equal(0, await app.RunAsync(["tag", "v4.0"]));
        Assert.Equal("v4.0", Assert.IsType<TagRequest>(service.LastRequest).Tag);

        Assert.Equal(0, await app.RunAsync(["tagExists", "--tag=v4.0"]));
        Assert.Equal(nameof(IDotSchemaService.TagExistsAsync), service.LastMethod);
    }

    [Fact]
    public async Task Dispatches_Generation_Utility_And_Subcommands()
    {
        var (app, service, _, _, _) = CreateHarness();

        Assert.Equal(0, await app.RunAsync(["diffChangeLog", "--reference-url=sqlite:r.db", "--url=sqlite:t.db", "--changelog-file=diff.xml", "--author=bot"]));
        var dcl = Assert.IsType<DiffChangeLogRequest>(service.LastRequest);
        Assert.Equal("diff.xml", dcl.OutputChangeLogFile);
        Assert.Equal("bot", dcl.Author);

        Assert.Equal(0, await app.RunAsync(["generateChangeLog", "--url=sqlite:t.db", "--output-file=gen.yaml"]));
        Assert.Equal("gen.yaml", Assert.IsType<GenerateChangeLogRequest>(service.LastRequest).OutputChangeLogFile);

        Assert.Equal(0, await app.RunAsync(["executeSQL", "--sql=SELECT 1;", "--delimiter=;"]));
        var exec = Assert.IsType<ExecuteSqlRequest>(service.LastRequest);
        Assert.Equal("SELECT 1;", exec.Sql);
        Assert.Equal(";", exec.Delimiter);

        Assert.Equal(0, await app.RunAsync(["dbDoc", "--output-directory=out-docs"]));
        Assert.Equal("out-docs", Assert.IsType<DbDocRequest>(service.LastRequest).OutputDirectory);

        Assert.Equal(0, await app.RunAsync(["checks", "show"]));
        Assert.Equal(nameof(IDotSchemaService.ChecksShowAsync), service.LastMethod);

        Assert.Equal(0, await app.RunAsync(["checks", "run", "--checks-scope=changelog", "--checks-settings-file=checks.yaml"]));
        var checksReq = Assert.IsType<ChecksRunRequest>(service.LastRequest);
        Assert.Equal("changelog", checksReq.ChecksScope);
        Assert.Equal("checks.yaml", checksReq.Config.ChangeLogProperties["checks-settings-file"]);

        Assert.Equal(0, await app.RunAsync(["checks-run", "--checksSettingsFile=custom.properties", "-Denv=ci"]));
        var checksRunReq = Assert.IsType<ChecksRunRequest>(service.LastRequest);
        Assert.Equal("custom.properties", checksRunReq.Config.ChangeLogProperties["checks-settings-file"]);
        Assert.Equal("ci", checksRunReq.Config.ChangeLogProperties["env"]);

        Assert.Equal(0, await app.RunAsync(["flow", "validate", "--flow-file=ci.yaml"]));
        Assert.Equal(nameof(IDotSchemaService.FlowValidateAsync), service.LastMethod);
        Assert.Equal("ci.yaml", Assert.IsType<FlowRequest>(service.LastRequest).FlowFile);

        Assert.Equal(0, await app.RunAsync(["convertChangeLog", "--changelog-file=in.xml", "--output-file=out.yaml", "--target-format=yaml"]));
        var conv = Assert.IsType<ConvertChangeLogRequest>(service.LastRequest);
        Assert.Equal(("in.xml", "out.yaml", "yaml"), (conv.SourceChangeLogFile, conv.TargetChangeLogFile, conv.TargetFormat));
    }

    [Fact]
    public async Task Missing_Required_Arguments_Return_ExitCode_One()
    {
        var (app, _, _, stderr, _) = CreateHarness();

        Assert.Equal(1, await app.RunAsync(["update-count"]));
        Assert.Equal(1, await app.RunAsync(["update-count", "--count=0"]));
        Assert.Equal(1, await app.RunAsync(["tag"]));
        Assert.Equal(1, await app.RunAsync(["rollback-to-date", "--date=not-a-date"]));
        Assert.Equal(1, await app.RunAsync(["execute-sql"]));
        Assert.Equal(1, await app.RunAsync(["db-doc"]));
        Assert.Equal(1, await app.RunAsync(["diff-changelog"]));
        Assert.Equal(1, await app.RunAsync(["generate-changelog"]));
        Assert.Equal(1, await app.RunAsync(["convert-changelog", "--changelog-file=a.xml"]));
        Assert.Equal(1, await app.RunAsync(["calculate-checksum"]));
        Assert.Equal(1, await app.RunAsync(["update-one-changeset", "--changeset-id=1"]));
        Assert.NotEmpty(stderr.ToString());
    }

    [Fact]
    public async Task Json_Format_Uses_DotSchemaJsonContext()
    {
        var (app, _, stdout, _, _) = CreateHarness();

        Assert.Equal(0, await app.RunAsync(["update", "--format=json"]));
        var update = JsonSerializer.Deserialize(stdout.ToString(), DotSchemaJsonContext.Default.UpdateResult);
        Assert.NotNull(update);
        Assert.True(update.Success);
        Assert.Equal("dep-1", update.DeploymentId);

        stdout.GetStringBuilder().Clear();
        Assert.Equal(0, await app.RunAsync(["status", "--format=json"]));
        var status = JsonSerializer.Deserialize(stdout.ToString(), DotSchemaJsonContext.Default.StatusResult);
        Assert.NotNull(status);
        Assert.Equal(1, status.PendingCount);

        stdout.GetStringBuilder().Clear();
        Assert.Equal(0, await app.RunAsync(["diff", "--format=json"]));
        var diff = JsonSerializer.Deserialize(stdout.ToString(), DotSchemaJsonContext.Default.DiffResult);
        Assert.NotNull(diff);
        Assert.Single(diff.Changes);

        stdout.GetStringBuilder().Clear();
        Assert.Equal(0, await app.RunAsync(["list-locks", "--format=json"]));
        var locks = JsonSerializer.Deserialize(stdout.ToString(), DotSchemaJsonContext.Default.LocksResult);
        Assert.NotNull(locks);
        Assert.True(locks.Locks[0].Locked);

        stdout.GetStringBuilder().Clear();
        Assert.Equal(0, await app.RunAsync(["history", "--format=json"]));
        var history = JsonSerializer.Deserialize(stdout.ToString(), DotSchemaJsonContext.Default.HistoryResult);
        Assert.NotNull(history);
        Assert.Single(history.Deployments);
    }

    [Fact]
    public async Task Human_Readable_Tables_And_OutputFile_Work()
    {
        var (app, _, stdout, _, written) = CreateHarness();

        Assert.Equal(0, await app.RunAsync(["history"]));
        Assert.Contains("AUTHOR", stdout.ToString());
        Assert.Contains("alice", stdout.ToString());

        stdout.GetStringBuilder().Clear();
        Assert.Equal(0, await app.RunAsync(["diff"]));
        Assert.Contains("MISSING", stdout.ToString());
        Assert.Contains("users", stdout.ToString());

        stdout.GetStringBuilder().Clear();
        Assert.Equal(0, await app.RunAsync(["update-sql", "--output-file=/out/migration.sql"]));
        Assert.Equal("CREATE TABLE users (id INT);\n", written["/out/migration.sql"]);
        Assert.Contains("/out/migration.sql", stdout.ToString());
    }

    [Fact]
    public async Task Logical_Failures_And_Exceptions_Return_NonZero()
    {
        var (app, service, _, stderr, _) = CreateHarness();

        service.ValidationResponse = new ValidationResult(false, ["bad checksum"], []);
        Assert.Equal(1, await app.RunAsync(["validate"]));

        service.ChecksRunResponse = new ChecksRunResult(false, 1, [new PolicyCheckFinding("Check1", "MAJOR", "failed")]);
        Assert.Equal(1, await app.RunAsync(["checks", "run"]));

        service.UpdateResponse = new UpdateResult(false, null, [], [], 5, []);
        Assert.Equal(1, await app.RunAsync(["update"]));

        service.ThrowOnCall = new ValidationFailedException("Validation failed", ["e1", "e2"]);
        stderr.GetStringBuilder().Clear();
        Assert.Equal(1, await app.RunAsync(["update"]));
        Assert.Contains("e1", stderr.ToString());
        Assert.Contains("e2", stderr.ToString());

        service.ThrowOnCall = new LockException("Database is locked by host-1");
        stderr.GetStringBuilder().Clear();
        Assert.Equal(1, await app.RunAsync(["update"]));
        Assert.Contains("locked by host-1", stderr.ToString());

        service.ThrowOnCall = new OperationCanceledException();
        Assert.Equal(130, await app.RunAsync(["update"]));
    }

    [Fact]
    public async Task Init_Project_Creates_Files_And_Respects_Force()
    {
        var (app, _, stdout, stderr, written) = CreateHarness();

        Assert.Equal(0, await app.RunAsync(["init", "project", "--project-dir=/newproj"]));
        Assert.True(written.ContainsKey("/newproj/dotschema.properties"));
        Assert.True(written.ContainsKey("/newproj/changelog.xml"));
        Assert.Contains("Initialized DotSchema project", stdout.ToString());

        // Second run without --force fails
        Assert.Equal(1, await app.RunAsync(["init", "project", "--project-dir=/newproj"]));
        Assert.Contains("--force", stderr.ToString());

        // With --force succeeds
        Assert.Equal(0, await app.RunAsync(["init", "project", "--project-dir=/newproj", "--force"]));
    }

    [Fact]
    public async Task Lazy_ServiceFactory_Is_Skipped_For_Version_Help_Init_And_Errors()
    {
        var factoryCalls = 0;
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        var written = new Dictionary<string, string>(StringComparer.Ordinal);
        var service = new FakeDotSchemaService();

        var app = new CliApp(
            serviceFactory: () =>
            {
                factoryCalls++;
                return service;
            },
            stdout,
            stderr,
            environmentVariables: new Dictionary<string, string>(),
            workingDirectory: "/work",
            fileExists: written.ContainsKey,
            readAllText: p => written[p],
            writeAllText: (p, c) => written[p] = c);

        Assert.Equal(0, await app.RunAsync(["--version"]));
        Assert.Equal(0, await app.RunAsync(["--help"]));
        Assert.Equal(0, await app.RunAsync(["help", "update"]));
        Assert.Equal(0, await app.RunAsync(["update", "--help"]));
        Assert.Equal(0, await app.RunAsync(["init", "project", "--project-dir=/lazy"]));
        Assert.Equal(1, await app.RunAsync(["unknown-cmd"]));
        Assert.Equal(1, await app.RunAsync(["update", "--unknown-flag"]));
        Assert.Equal(0, factoryCalls);

        Assert.Equal(0, await app.RunAsync(["status"]));
        Assert.Equal(1, factoryCalls);
        Assert.Equal(0, await app.RunAsync(["validate"]));
        Assert.Equal(1, factoryCalls);
    }
}
