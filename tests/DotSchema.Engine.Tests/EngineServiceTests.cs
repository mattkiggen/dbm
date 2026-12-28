using DotSchema.Core.Abstractions;
using DotSchema.Core.Changes;
using DotSchema.Core.Checksum;
using DotSchema.Core.Exceptions;
using DotSchema.Core.Expressions;
using DotSchema.Core.Model;
using DotSchema.Core.Preconditions;
using DotSchema.Core.Sql;
using Xunit;

namespace DotSchema.Engine.Tests;

public sealed class EngineServiceTests
{
    [Fact]
    public async Task Update_Creates14ColumnTrackingTable_AndRecordsMetadata()
    {
        var h = new EngineTestHarness();
        h.Loader.NextChangeLog = new DatabaseChangeLog
        {
            FilePath = "db/changelog.xml",
            ChangeSets =
            [
                new ChangeSet
                {
                    Id = "1",
                    Author = "alice",
                    FilePath = "db/changelog.xml",
                    Comment = "create users",
                    Context = "prod",
                    Labels = "v1",
                    Changes =
                    [
                        new CreateTableChange
                        {
                            TableName = "users",
                            Columns = [new ColumnConfig { Name = "id", Type = "INT" }]
                        },
                        new TagDatabaseChange { Tag = "v1.0" }
                    ]
                }
            ]
        };

        var result = await h.Service.UpdateAsync(new UpdateRequest(h.Config()));

        Assert.True(result.Success);
        Assert.Single(result.ExecutedChangeSets);
        Assert.NotNull(result.DeploymentId);
        Assert.True(h.Connection.ChangeLogTableExists);
        Assert.True(h.Connection.LockTableExists);
        Assert.False(h.Connection.LockRow.Locked);
        Assert.Single(h.Connection.HistoryRows);

        var row = h.Connection.HistoryRows[0];
        Assert.Equal("1", row.Id);
        Assert.Equal("alice", row.Author);
        Assert.Equal(1, row.OrderExecuted);
        Assert.Equal(ExecType.Executed, row.ExecType);
        Assert.Equal("v1.0", row.Tag);
        Assert.Equal("create users", row.Comments);
        Assert.Equal("prod", row.Contexts);
        Assert.Equal("v1", row.Labels);
        Assert.Equal(ChangeLogHistoryService.LiquibaseVersion, row.LiquibaseVersion);
        Assert.StartsWith("9:", row.Md5Sum);
    }

    [Fact]
    public async Task Update_RespectsDbmsContextLabelsIgnoreAndRunOrder()
    {
        var h = new EngineTestHarness();
        h.Loader.NextChangeLog = new DatabaseChangeLog
        {
            FilePath = "db/changelog.xml",
            ChangeSets =
            [
                new ChangeSet { Id = "last", Author = "a", FilePath = "db/changelog.xml", RunOrder = RunOrder.Last, Changes = [new SqlChange { Sql = "SELECT 3" }] },
                new ChangeSet { Id = "ignored", Author = "a", FilePath = "db/changelog.xml", Ignore = true, Changes = [new SqlChange { Sql = "SELECT 0" }] },
                new ChangeSet { Id = "pgonly", Author = "a", FilePath = "db/changelog.xml", Dbms = "postgresql", Changes = [new SqlChange { Sql = "SELECT 9" }] },
                new ChangeSet { Id = "devonly", Author = "a", FilePath = "db/changelog.xml", Context = "dev", Changes = [new SqlChange { Sql = "SELECT 8" }] },
                new ChangeSet { Id = "lblonly", Author = "a", FilePath = "db/changelog.xml", Labels = "beta", Changes = [new SqlChange { Sql = "SELECT 7" }] },
                new ChangeSet { Id = "normal", Author = "a", FilePath = "db/changelog.xml", Context = "prod", Labels = "core", Changes = [new SqlChange { Sql = "SELECT 2" }] },
                new ChangeSet { Id = "first", Author = "a", FilePath = "db/changelog.xml", RunOrder = RunOrder.First, Changes = [new SqlChange { Sql = "SELECT 1" }] }
            ]
        };

        var cfg = h.Config() with { Contexts = "prod", LabelFilter = "core" };
        var res = await h.Service.UpdateAsync(new UpdateRequest(cfg));

        Assert.Equal(["first", "normal", "last"], res.ExecutedChangeSets.Select(c => c.Id));
    }

    [Fact]
    public async Task Update_ChecksumMismatch_Halt_ValidCheckSum_RunOnChange_RunAlways_AndClearChecksums()
    {
        var h = new EngineTestHarness();
        var cs = new ChangeSet
        {
            Id = "cs1",
            Author = "bob",
            FilePath = "db/changelog.xml",
            Changes = [new SqlChange { Sql = "SELECT 1" }]
        };
        h.Loader.NextChangeLog = new DatabaseChangeLog { FilePath = "db/changelog.xml", ChangeSets = [cs] };
        await h.Service.UpdateAsync(new UpdateRequest(h.Config()));

        // Modify SQL -> should throw ChecksumValidationException
        var modified = cs with { Changes = [new SqlChange { Sql = "SELECT 2" }] };
        h.Loader.NextChangeLog = new DatabaseChangeLog { FilePath = "db/changelog.xml", ChangeSets = [modified] };
        await Assert.ThrowsAsync<ChecksumValidationException>(() => h.Service.UpdateAsync(new UpdateRequest(h.Config())));

        // validCheckSum=ANY suppresses failure
        var validAny = modified with { ValidCheckSums = ["ANY"] };
        h.Loader.NextChangeLog = new DatabaseChangeLog { FilePath = "db/changelog.xml", ChangeSets = [validAny] };
        var resAny = await h.Service.UpdateAsync(new UpdateRequest(h.Config()));
        Assert.Empty(resAny.ExecutedChangeSets);

        // onValidationFail=MARK_RAN skips with warning
        var markRan = modified with { OnValidationFail = OnValidationFail.MarkRan };
        h.Loader.NextChangeLog = new DatabaseChangeLog { FilePath = "db/changelog.xml", ChangeSets = [markRan] };
        var resMark = await h.Service.UpdateAsync(new UpdateRequest(h.Config()));
        Assert.Single(resMark.SkippedChangeSets);
        Assert.Equal(ExecType.MarkRan, resMark.SkippedChangeSets[0].ExecType);

        // runOnChange reruns and updates checksum
        var runOnChange = modified with { RunOnChange = true };
        h.Loader.NextChangeLog = new DatabaseChangeLog { FilePath = "db/changelog.xml", ChangeSets = [runOnChange] };
        var resRoc = await h.Service.UpdateAsync(new UpdateRequest(h.Config()));
        Assert.Single(resRoc.ExecutedChangeSets);
        Assert.Equal(ExecType.Reran, resRoc.ExecutedChangeSets[0].ExecType);

        // runAlways always reruns
        var runAlways = modified with { RunAlways = true };
        h.Loader.NextChangeLog = new DatabaseChangeLog { FilePath = "db/changelog.xml", ChangeSets = [runAlways] };
        var resAlways = await h.Service.UpdateAsync(new UpdateRequest(h.Config()));
        Assert.Single(resAlways.ExecutedChangeSets);
        Assert.Equal(ExecType.Reran, resAlways.ExecutedChangeSets[0].ExecType);

        // clear-checksums nulls stored MD5SUM; next update backfills it
        await h.Service.ClearChecksumsAsync(h.Config());
        Assert.Null(h.Connection.HistoryRows[0].Md5Sum);
        await h.Service.UpdateAsync(new UpdateRequest(h.Config()));
        Assert.Equal(CanonicalChecksumCalculator.ComputeChangeSetChecksum(runAlways), h.Connection.HistoryRows[0].Md5Sum);
    }

    [Fact]
    public async Task LockService_Contention_TimesOutAndReleaseLocksClearsIt()
    {
        var h = new EngineTestHarness();
        h.Connection.LockTableExists = true;
        h.Connection.LockRow = new DatabaseChangeLogLock
        {
            Id = 1,
            Locked = true,
            LockedBy = "other-host",
            LockGranted = DateTimeOffset.UtcNow
        };
        h.Loader.NextChangeLog = new DatabaseChangeLog { FilePath = "db/changelog.xml" };

        var ex = await Assert.ThrowsAsync<LockException>(() => h.Service.UpdateAsync(new UpdateRequest(h.Config() with { LockWaitTimeSeconds = 0 })));
        Assert.Equal("other-host", ex.LockedBy);

        var locks = await h.Service.ListLocksAsync(h.Config());
        Assert.True(locks.Locks[0].Locked);

        await h.Service.ReleaseLocksAsync(h.Config());
        var locksAfter = await h.Service.ListLocksAsync(h.Config());
        Assert.False(locksAfter.Locks[0].Locked);
    }

    [Fact]
    public async Task PreconditionEvaluator_CoversAll20TypesAndModes()
    {
        var h = new EngineTestHarness();
        h.Introspector.Tables.Add("users");
        h.Introspector.Columns.Add("users.id");
        h.Introspector.Indexes.Add("idx_users");
        h.Introspector.Views.Add("v_users");
        h.Introspector.ForeignKeys.Add("fk_orders_user");
        h.Introspector.PrimaryKeys.Add("pk_users");
        h.Introspector.UniqueConstraints.Add("uq_users_email");
        h.Introspector.Sequences.Add("seq_users");
        h.Connection.ScalarInterceptor = sql =>
        {
            if (sql.Contains("COUNT(*)", StringComparison.OrdinalIgnoreCase) && sql.Contains("\"users\"")) return 0L;
            if (sql.Contains("SELECT 42", StringComparison.OrdinalIgnoreCase)) return 42;
            return null;
        };
        h.Extensions.RegisterPrecondition("my.Check", new AlwaysPassCustomPrecondition(true));

        var evaluator = new PreconditionEvaluator();
        var ctx = new PreconditionEvaluationContext
        {
            Connection = h.Connection,
            Dialect = h.Dialect,
            Introspector = h.Introspector,
            RanChangeSets = [new RanChangeSet { Id = "init", Author = "a", FileName = "init.xml" }],
            Config = h.Config(),
            Properties = new PropertySubstitutor(new Dictionary<string, string> { ["env"] = "prod" }),
            CustomExtensions = h.Extensions,
            QuotingStrategy = ObjectQuotingStrategy.Legacy
        };

        var allPassing = new PreconditionSet
        {
            Preconditions =
            [
                new AndPrecondition
                {
                    Preconditions =
                    [
                        new DbmsPrecondition { Type = "sqlite" },
                        new RunningAsPrecondition { Username = "testuser" },
                        new ChangeSetExecutedPrecondition { Id = "init", Author = "a", ChangeLogFile = "init.xml" },
                        new ChangeLogPropertyDefinedPrecondition { Property = "env", Value = "prod" },
                        new TableExistsPrecondition { TableName = "users" },
                        new ColumnExistsPrecondition { TableName = "users", ColumnName = "id" },
                        new IndexExistsPrecondition { IndexName = "idx_users" },
                        new ViewExistsPrecondition { ViewName = "v_users" },
                        new ForeignKeyConstraintExistsPrecondition { ForeignKeyName = "fk_orders_user" },
                        new PrimaryKeyExistsPrecondition { PrimaryKeyName = "pk_users" },
                        new UniqueConstraintExistsPrecondition { ConstraintName = "uq_users_email" },
                        new SequenceExistsPrecondition { SequenceName = "seq_users" },
                        new RowCountPrecondition { TableName = "users", ExpectedRows = 0 },
                        new TableIsEmptyPrecondition { TableName = "users" },
                        new SqlCheckPrecondition { Sql = "SELECT 42", ExpectedResult = "42" },
                        new ExpectedQuotingStrategyPrecondition { Strategy = ObjectQuotingStrategy.Legacy },
                        new CustomPrecondition { ClassName = "my.Check" }
                    ]
                },
                new OrPrecondition
                {
                    Preconditions =
                    [
                        new DbmsPrecondition { Type = "oracle" },
                        new TableExistsPrecondition { TableName = "users" }
                    ]
                },
                new NotPrecondition
                {
                    Preconditions = [new TableExistsPrecondition { TableName = "nonexistent" }]
                }
            ]
        };

        var outcome = await evaluator.EvaluateAsync(allPassing, ctx);
        Assert.Equal(PreconditionDisposition.Proceed, outcome.Disposition);

        // onFail modes
        var failing = new PreconditionSet
        {
            OnFail = PreconditionOnFail.Continue,
            Preconditions = [new TableExistsPrecondition { TableName = "missing" }]
        };
        Assert.Equal(PreconditionDisposition.Skip, (await evaluator.EvaluateAsync(failing, ctx)).Disposition);
        Assert.Equal(PreconditionDisposition.MarkRan, (await evaluator.EvaluateAsync(failing with { OnFail = PreconditionOnFail.MarkRan }, ctx)).Disposition);
        Assert.Equal(PreconditionDisposition.Proceed, (await evaluator.EvaluateAsync(failing with { OnFail = PreconditionOnFail.Warn }, ctx)).Disposition);
        await Assert.ThrowsAsync<PreconditionFailedException>(() => evaluator.EvaluateAsync(failing with { OnFail = PreconditionOnFail.Halt, OnFailMessage = "nope" }, ctx));

        // onError modes
        var erroring = new PreconditionSet
        {
            OnError = PreconditionOnError.Warn,
            Preconditions = [new CustomPrecondition { ClassName = "unregistered" }]
        };
        Assert.Equal(PreconditionDisposition.Proceed, (await evaluator.EvaluateAsync(erroring, ctx)).Disposition);
        await Assert.ThrowsAsync<PreconditionErrorException>(() => evaluator.EvaluateAsync(erroring with { OnError = PreconditionOnError.Halt }, ctx));

        // onSqlOutput modes
        var sqlCtx = ctx with { IsSqlOutputMode = true };
        Assert.Equal(PreconditionDisposition.Proceed, (await evaluator.EvaluateAsync(failing with { OnSqlOutput = PreconditionOnSqlOutput.Ignore }, sqlCtx)).Disposition);
        await Assert.ThrowsAsync<PreconditionFailedException>(() => evaluator.EvaluateAsync(failing with { OnSqlOutput = PreconditionOnSqlOutput.Fail }, sqlCtx));
        Assert.Equal(PreconditionDisposition.Skip, (await evaluator.EvaluateAsync(failing with { OnSqlOutput = PreconditionOnSqlOutput.Test }, sqlCtx)).Disposition);
    }

    [Fact]
    public async Task ModifySql_AppliedExactlyOnce_NotDoubleAppliedByDialect()
    {
        var h = new EngineTestHarness();
        h.Loader.NextChangeLog = new DatabaseChangeLog
        {
            FilePath = "db/changelog.xml",
            ModifySqlRules =
            [
                new ModifySqlRule { Mode = ModifySqlMode.Prepend, Value = "/*PRE*/ " },
                new ModifySqlRule { Mode = ModifySqlMode.Append, Value = " /*POST*/", ApplyToRollback = true }
            ],
            ChangeSets =
            [
                new ChangeSet
                {
                    Id = "1",
                    Author = "a",
                    FilePath = "db/changelog.xml",
                    Changes =
                    [
                        new CreateTableChange
                        {
                            TableName = "items",
                            Columns = [new ColumnConfig { Name = "id", Type = "INT" }]
                        }
                    ]
                }
            ]
        };

        var sql = await h.Service.UpdateSqlAsync(new UpdateRequest(h.Config()));
        var createLine = sql.Sql.Split('\n').First(l => l.Contains("CREATE TABLE \"items\"", StringComparison.Ordinal));
        Assert.Equal(1, CountOccurrences(createLine, "/*PRE*/"));
        Assert.Equal(1, CountOccurrences(createLine, "/*POST*/"));

        var rbSql = await h.Service.FutureRollbackSqlAsync(new FutureRollbackRequest(h.Config()));
        var dropLine = rbSql.Sql.Split('\n').First(l => l.Contains("DROP TABLE \"items\"", StringComparison.Ordinal));
        Assert.Equal(0, CountOccurrences(dropLine, "/*PRE*/"));
        Assert.Equal(1, CountOccurrences(dropLine, "/*POST*/"));
    }

    [Fact]
    public async Task SpecialChanges_SqlFile_LoadData_LoadUpdateData_Custom_Output_Stop_FailOnError()
    {
        var h = new EngineTestHarness();
        h.Resources.Files["db/seed.sql"] = "INSERT INTO t VALUES (1); INSERT INTO t VALUES (2);";
        h.Resources.Files["db/data.csv"] = "id,name,active,skipcol\n1,Alice,true,x\n2,Bob,false,y";
        h.Extensions.RegisterChange("custom.Hello", new SampleCustomChange());

        h.Connection.ScalarInterceptor = sql =>
        {
            if (sql.Contains("SELECT COUNT(*)", StringComparison.OrdinalIgnoreCase) && sql.Contains("\"users\""))
            {
                return sql.Contains("= 1") ? 1L : 0L; // row id=1 exists -> UPDATE; id=2 missing -> INSERT
            }

            return null;
        };

        h.Loader.NextChangeLog = new DatabaseChangeLog
        {
            FilePath = "db/changelog.xml",
            ChangeSets =
            [
                new ChangeSet
                {
                    Id = "specials",
                    Author = "dev",
                    FilePath = "db/changelog.xml",
                    Changes =
                    [
                        new SqlFileChange { Path = "seed.sql", RelativeToChangelogFile = true },
                        new LoadDataChange
                        {
                            TableName = "users",
                            File = "data.csv",
                            RelativeToChangelogFile = true,
                            Columns =
                            [
                                new LoadDataColumnConfig { Header = "id", Type = LoadDataColumnType.Numeric },
                                new LoadDataColumnConfig { Header = "name", Type = LoadDataColumnType.String },
                                new LoadDataColumnConfig { Header = "active", Type = LoadDataColumnType.Boolean },
                                new LoadDataColumnConfig { Header = "skipcol", Type = LoadDataColumnType.Skip }
                            ]
                        },
                        new LoadUpdateDataChange
                        {
                            TableName = "users",
                            File = "data.csv",
                            RelativeToChangelogFile = true,
                            PrimaryKey = "id",
                            Columns =
                            [
                                new LoadDataColumnConfig { Header = "id", Type = LoadDataColumnType.Numeric },
                                new LoadDataColumnConfig { Header = "name", Type = LoadDataColumnType.String },
                                new LoadDataColumnConfig { Header = "active", Type = LoadDataColumnType.Boolean },
                                new LoadDataColumnConfig { Header = "skipcol", Type = LoadDataColumnType.Skip }
                            ]
                        },
                        new CustomChange { ClassName = "custom.Hello", Params = new Dictionary<string, string> { ["msg"] = "hi" } },
                        new OutputChange { Message = "hello output" }
                    ]
                }
            ]
        };

        var res = await h.Service.UpdateAsync(new UpdateRequest(h.Config()));
        Assert.True(res.Success);
        Assert.Contains(h.Connection.ExecutedSql, s => s.Contains("INSERT INTO t VALUES (1)"));
        Assert.Contains(h.Connection.ExecutedSql, s => s.Contains("INSERT INTO t VALUES (2)"));
        Assert.Contains(h.Connection.ExecutedSql, s => s.Contains("INSERT INTO \"users\" (\"id\", \"name\", \"active\") VALUES (1, 'Alice', 1)"));
        Assert.Contains(h.Connection.ExecutedSql, s => s.Contains("UPDATE \"users\" SET \"name\" = 'Alice'"));
        Assert.Contains(h.Connection.ExecutedSql, s => s.Contains("-- CUSTOM: hi"));
        Assert.Contains(res.Warnings, w => w.Contains("hello output"));

        // StopChange throws DotSchemaException
        h.Loader.NextChangeLog = new DatabaseChangeLog
        {
            FilePath = "db/changelog.xml",
            ChangeSets = [new ChangeSet { Id = "stopper", Author = "dev", FilePath = "db/changelog.xml", Changes = [new StopChange { Message = "halt!" }] }]
        };
        var stopEx = await Assert.ThrowsAsync<DotSchemaException>(() => h.Service.UpdateAsync(new UpdateRequest(h.Config())));
        Assert.Contains("halt!", stopEx.Message);

        // failOnError=false catches error and rolls back transaction
        h.Connection.NonQueryInterceptor = sql => sql.Contains("BOOM") ? throw new InvalidOperationException("boom") : null;
        h.Loader.NextChangeLog = new DatabaseChangeLog
        {
            FilePath = "db/changelog.xml",
            ChangeSets = [new ChangeSet { Id = "softfail", Author = "dev", FilePath = "db/changelog.xml", FailOnError = false, Changes = [new SqlChange { Sql = "BOOM" }] }]
        };
        var softRes = await h.Service.UpdateAsync(new UpdateRequest(h.Config()));
        Assert.Single(softRes.SkippedChangeSets);
        Assert.Equal(ExecType.Failed, softRes.SkippedChangeSets[0].ExecType);
        Assert.Contains(h.Connection.Transactions, tx => tx.RolledBack);
    }

    [Fact]
    public async Task History_Tag_TagExists_Sync_And_MarkNextChangeSetRan()
    {
        var h = new EngineTestHarness();
        h.Loader.NextChangeLog = new DatabaseChangeLog
        {
            FilePath = "db/changelog.xml",
            ChangeSets =
            [
                new ChangeSet { Id = "1", Author = "a", FilePath = "db/changelog.xml", Changes = [new SqlChange { Sql = "SELECT 1" }] },
                new ChangeSet { Id = "2", Author = "a", FilePath = "db/changelog.xml", Changes = [new SqlChange { Sql = "SELECT 2" }, new TagDatabaseChange { Tag = "rel-2" }] },
                new ChangeSet { Id = "3", Author = "a", FilePath = "db/changelog.xml", Changes = [new SqlChange { Sql = "SELECT 3" }] }
            ]
        };

        // mark-next-changeset-ran
        var mark = await h.Service.MarkNextChangeSetRanAsync(h.Config());
        Assert.Single(mark.ExecutedChangeSets);
        Assert.DoesNotContain(h.Connection.ExecutedSql, s => s == "SELECT 1");

        // changelog-sync-to-tag
        var sync = await h.Service.ChangeLogSyncToTagAsync(new UpdateToTagRequest(h.Config(), "rel-2"));
        Assert.Single(sync.ExecutedChangeSets);
        Assert.Equal("2", sync.ExecutedChangeSets[0].Id);

        Assert.True((await h.Service.TagExistsAsync(new TagRequest(h.Config(), "rel-2"))).Exists);
        await h.Service.TagAsync(new TagRequest(h.Config(), "manual-tag"));
        Assert.True((await h.Service.TagExistsAsync(new TagRequest(h.Config(), "manual-tag"))).Exists);

        var history = await h.Service.HistoryAsync(h.Config());
        Assert.Equal(2, history.Deployments.Count);

        var status = await h.Service.StatusAsync(new StatusRequest(h.Config()));
        Assert.Equal(1, status.PendingCount);
        Assert.Equal("3", status.PendingChangeSets[0].Id);
    }

    private static int CountOccurrences(string text, string pattern)
    {
        var count = 0;
        var idx = 0;
        while ((idx = text.IndexOf(pattern, idx, StringComparison.Ordinal)) >= 0)
        {
            count++;
            idx += pattern.Length;
        }

        return count;
    }

    private sealed class AlwaysPassCustomPrecondition(bool passed) : ICustomPrecondition
    {
        public string Name => "my.Check";
        public Task<PreconditionCheckResult> CheckAsync(IReadOnlyDictionary<string, string> parameters, IDatabaseConnection connection, IDatabaseDialect dialect, CancellationToken ct = default) =>
            Task.FromResult(new PreconditionCheckResult(passed, passed ? null : "failed"));
    }

    private sealed class SampleCustomChange : ICustomChange
    {
        public string Name => "custom.Hello";
        public IReadOnlyList<SqlStatement> GenerateStatements(IReadOnlyDictionary<string, string> parameters, IDatabaseDialect dialect, SqlGenerationContext context) =>
            [new SqlStatement($"-- CUSTOM: {parameters.GetValueOrDefault("msg")}")];
        public IReadOnlyList<SqlStatement> GenerateRollbackStatements(IReadOnlyDictionary<string, string> parameters, IDatabaseDialect dialect, SqlGenerationContext context) =>
            [new SqlStatement($"-- CUSTOM ROLLBACK: {parameters.GetValueOrDefault("msg")}")];
    }
}
