using DotSchema.Core.Abstractions;
using DotSchema.Core.Changes;
using DotSchema.Core.Exceptions;
using DotSchema.Core.Expressions;
using DotSchema.Core.Model;
using DotSchema.Core.Snapshot;
using Xunit;

namespace DotSchema.Engine.Tests;

public sealed class RollbackDiffDocsChecksFlowTests
{
    [Fact]
    public async Task Rollback_ToTag_Count_ToDate_OneChangeSet_FutureRollback_And_UpdateTestingRollback()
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
                    Author = "a",
                    FilePath = "db/changelog.xml",
                    Changes = [new CreateTableChange { TableName = "t1", Columns = [new ColumnConfig { Name = "id", Type = "INT" }] }, new TagDatabaseChange { Tag = "v1" }]
                },
                new ChangeSet
                {
                    Id = "2",
                    Author = "a",
                    FilePath = "db/changelog.xml",
                    Changes = [new CreateTableChange { TableName = "t2", Columns = [new ColumnConfig { Name = "id", Type = "INT" }] }]
                },
                new ChangeSet
                {
                    Id = "3",
                    Author = "a",
                    FilePath = "db/changelog.xml",
                    Changes = [new SqlChange { Sql = "SELECT 3" }],
                    Rollbacks = [new RollbackDefinition { RawSql = "SELECT 'undo-3'" }]
                }
            ]
        };

        // future-rollback-sql before anything runs
        var futureSql = await h.Service.FutureRollbackSqlAsync(new FutureRollbackRequest(h.Config()));
        Assert.Contains("SELECT 'undo-3'", futureSql.Sql);
        Assert.Contains("DROP TABLE \"t2\"", futureSql.Sql);
        Assert.Contains("DROP TABLE \"t1\"", futureSql.Sql);

        var futureCountSql = await h.Service.FutureRollbackCountSqlAsync(new FutureRollbackCountRequest(h.Config(), 1));
        Assert.Single(futureCountSql.IncludedChangeSets);

        var futureFromTagSql = await h.Service.FutureRollbackFromTagSqlAsync(new FutureRollbackFromTagRequest(h.Config(), "v1"));
        Assert.Equal(["3", "2"], futureFromTagSql.IncludedChangeSets.Select(c => c.Id));

        // update-testing-rollback leaves everything applied
        var utr = await h.Service.UpdateTestingRollbackAsync(new UpdateRequest(h.Config()));
        Assert.True(utr.Success);
        Assert.Equal(3, h.Connection.HistoryRows.Count);

        // rollback-count-sql & rollback-count
        var rbCountSql = await h.Service.RollbackCountSqlAsync(new RollbackCountRequest(h.Config(), 1));
        Assert.Contains("SELECT 'undo-3'", rbCountSql.Sql);
        var rbCount = await h.Service.RollbackCountAsync(new RollbackCountRequest(h.Config(), 1));
        Assert.Single(rbCount.RolledBackChangeSets);
        Assert.Equal(2, h.Connection.HistoryRows.Count);

        // rollback to tag v1
        var rbTag = await h.Service.RollbackAsync(new RollbackToTagRequest(h.Config(), "v1"));
        Assert.Single(rbTag.RolledBackChangeSets);
        Assert.Equal("2", rbTag.RolledBackChangeSets[0].Id);
        Assert.Single(h.Connection.HistoryRows);

        // rollback-one-changeset
        var rbOne = await h.Service.RollbackOneChangeSetAsync(new RollbackOneChangeSetRequest(h.Config(), "1", "a"));
        Assert.Single(rbOne.RolledBackChangeSets);
        Assert.Empty(h.Connection.HistoryRows);

        // rollback-to-date
        await h.Service.UpdateAsync(new UpdateRequest(h.Config()));
        var futureDate = DateTimeOffset.UtcNow.AddDays(-1);
        var rbDate = await h.Service.RollbackToDateAsync(new RollbackToDateRequest(h.Config(), futureDate));
        Assert.Equal(3, rbDate.RolledBackChangeSets.Count);
    }

    [Fact]
    public async Task Rollback_EmptyNoOp_ReferencedChangeSet_And_ImpossibleRollback()
    {
        var h = new EngineTestHarness();
        h.Loader.NextChangeLog = new DatabaseChangeLog
        {
            FilePath = "db/changelog.xml",
            ChangeSets =
            [
                new ChangeSet
                {
                    Id = "ref-target",
                    Author = "a",
                    FilePath = "db/changelog.xml",
                    Changes = [new SqlChange { Sql = "SELECT 'reused'" }],
                    Rollbacks = [new RollbackDefinition { IsExplicitEmpty = true }]
                },
                new ChangeSet
                {
                    Id = "uses-ref",
                    Author = "a",
                    FilePath = "db/changelog.xml",
                    Changes = [new SqlChange { Sql = "SELECT 'fwd'" }],
                    Rollbacks = [new RollbackDefinition { ChangeSetId = "ref-target", ChangeSetAuthor = "a" }]
                },
                new ChangeSet
                {
                    Id = "no-rb",
                    Author = "a",
                    FilePath = "db/changelog.xml",
                    Changes = [new SqlChange { Sql = "DELETE FROM x" }]
                }
            ]
        };

        await h.Service.UpdateAsync(new UpdateRequest(h.Config()));

        // no-rb throws RollbackImpossibleException
        await Assert.ThrowsAsync<RollbackImpossibleException>(() =>
            h.Service.RollbackOneChangeSetAsync(new RollbackOneChangeSetRequest(h.Config(), "no-rb", "a")));

        // uses-ref executes referenced changeset SQL
        await h.Service.RollbackOneChangeSetAsync(new RollbackOneChangeSetRequest(h.Config(), "uses-ref", "a"));
        Assert.Contains(h.Connection.ExecutedSql, s => s.Contains("SELECT 'reused'"));

        // ref-target has explicit empty rollback -> succeeds silently
        await h.Service.RollbackOneChangeSetAsync(new RollbackOneChangeSetRequest(h.Config(), "ref-target", "a"));
    }

    [Fact]
    public void DiffEngine_And_Generator_ProduceDependencyOrderedChanges()
    {
        var diffEngine = new DiffEngine();
        var refSnap = new DatabaseSnapshot
        {
            DatabaseProductName = "RefDB",
            DialectName = "postgresql",
            Schemas =
            [
                new SchemaSnapshot
                {
                    Name = "public",
                    Sequences = [new SequenceSnapshot { Name = "order_seq", StartValue = 1, IncrementBy = 1 }],
                    Views = [new ViewSnapshot { Name = "active_orders", Definition = "SELECT * FROM orders" }],
                    Tables =
                    [
                        new TableSnapshot
                        {
                            Name = "users",
                            Columns = [new ColumnSnapshot { Name = "id", DataType = "INT", Nullable = false, OrdinalPosition = 1 }],
                            PrimaryKey = new PrimaryKeySnapshot { Name = "pk_users", TableName = "users", ColumnNames = ["id"] }
                        },
                        new TableSnapshot
                        {
                            Name = "orders",
                            Columns =
                            [
                                new ColumnSnapshot { Name = "id", DataType = "INT", Nullable = false, OrdinalPosition = 1 },
                                new ColumnSnapshot { Name = "user_id", DataType = "INT", Nullable = false, OrdinalPosition = 2 }
                            ],
                            PrimaryKey = new PrimaryKeySnapshot { Name = "pk_orders", TableName = "orders", ColumnNames = ["id", "user_id"] },
                            Indexes = [new IndexSnapshot { Name = "idx_orders_user", TableName = "orders", ColumnNames = ["user_id"] }],
                            ForeignKeys = [new ForeignKeySnapshot { Name = "fk_orders_user", BaseTableName = "orders", BaseColumnNames = ["user_id"], ReferencedTableName = "users", ReferencedColumnNames = ["id"] }]
                        }
                    ]
                }
            ]
        };
        var tgtSnap = new DatabaseSnapshot
        {
            DatabaseProductName = "TgtDB",
            DialectName = "postgresql",
            Schemas = [new SchemaSnapshot { Name = "public", Tables = [new TableSnapshot { Name = "DATABASECHANGELOG" }] }]
        };

        var diff = diffEngine.Compare(refSnap, tgtSnap, DiffTypes.AllSchema);
        Assert.False(diff.AreEqual);
        // Tracking table must be excluded
        Assert.DoesNotContain(diff.Changes, c => c.ObjectName.Equals("DATABASECHANGELOG", StringComparison.OrdinalIgnoreCase));

        var order = diff.GeneratedChanges.Select(c => c.ChangeName).ToList();
        Assert.True(order.IndexOf("createSequence") < order.IndexOf("createTable"));
        Assert.True(order.IndexOf("createTable") < order.IndexOf("addPrimaryKey")); // composite PK
        Assert.True(order.IndexOf("addPrimaryKey") < order.IndexOf("createIndex"));
        Assert.True(order.IndexOf("createIndex") < order.IndexOf("addForeignKeyConstraint"));
        Assert.True(order.IndexOf("addForeignKeyConstraint") < order.IndexOf("createView"));

        // diff-types filtering
        var tablesOnly = diffEngine.Compare(refSnap, tgtSnap, DiffTypes.Tables);
        Assert.All(tablesOnly.Changes, c => Assert.Equal("table", c.ObjectType));

        // SQLite autoindex single-column unique constraints should be inlined on CreateTableChange without redundant AddUniqueConstraintChange
        var sqliteRef = new DatabaseSnapshot
        {
            DatabaseProductName = "SQLite",
            DialectName = "sqlite",
            Schemas =
            [
                new SchemaSnapshot
                {
                    Name = "main",
                    Tables =
                    [
                        new TableSnapshot
                        {
                            Name = "customers",
                            Columns =
                            [
                                new ColumnSnapshot { Name = "id", DataType = "INTEGER", Nullable = false, OrdinalPosition = 1 },
                                new ColumnSnapshot { Name = "email", DataType = "TEXT", Nullable = false, OrdinalPosition = 2 }
                            ],
                            PrimaryKey = new PrimaryKeySnapshot { TableName = "customers", ColumnNames = ["id"] },
                            UniqueConstraints =
                            [
                                new UniqueConstraintSnapshot { Name = "sqlite_autoindex_customers_1", TableName = "customers", ColumnNames = ["email"] },
                                new UniqueConstraintSnapshot { Name = "uq_custom", TableName = "customers", ColumnNames = ["id", "email"] }
                            ]
                        }
                    ]
                }
            ]
        };
        var emptySqlite = new DatabaseSnapshot { DatabaseProductName = "empty", DialectName = "sqlite" };
        var sqliteDiff = diffEngine.Compare(sqliteRef, emptySqlite, DiffTypes.AllSchema);
        var createCustomers = Assert.IsType<CreateTableChange>(sqliteDiff.GeneratedChanges.Single(c => c is CreateTableChange));
        Assert.True(createCustomers.Columns.Single(c => c.Name == "email").Constraints?.Unique);
        var uniqueChanges = sqliteDiff.GeneratedChanges.OfType<AddUniqueConstraintChange>().ToList();
        Assert.Single(uniqueChanges);
        Assert.Equal("uq_custom", uniqueChanges[0].ConstraintName);
    }

    [Fact]
    public async Task DbDocGenerator_GeneratesAllHtmlArtifacts()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"dotschema_dbdoc_{Guid.NewGuid():N}");
        try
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
                        Changes = [new CreateTableChange { TableName = "users", Columns = [new ColumnConfig { Name = "id", Type = "INT" }] }]
                    }
                ]
            };
            h.Introspector.SnapshotData = new DatabaseSnapshot
            {
                DatabaseProductName = "SQLite",
                DialectName = "sqlite",
                Schemas =
                [
                    new SchemaSnapshot
                    {
                        Name = "main",
                        Tables =
                        [
                            new TableSnapshot
                            {
                                Name = "users",
                                Columns = [new ColumnSnapshot { Name = "id", DataType = "INT", Nullable = false }]
                            }
                        ]
                    }
                ]
            };

            var res = await h.Service.DbDocAsync(new DbDocRequest(h.Config(), tempDir));
            Assert.True(File.Exists(Path.Combine(tempDir, "index.html")));
            Assert.True(File.Exists(Path.Combine(tempDir, "global", "stylesheet.css")));
            Assert.True(File.Exists(Path.Combine(tempDir, "authors", "index.html")));
            Assert.True(File.Exists(Path.Combine(tempDir, "changelogs", "index.html")));
            Assert.True(File.Exists(Path.Combine(tempDir, "tables", "index.html")));
            Assert.True(File.Exists(Path.Combine(tempDir, "tables", "users.html")));
            Assert.True(File.Exists(Path.Combine(tempDir, "pending", "sql.html")));
            Assert.True(File.Exists(Path.Combine(tempDir, "pending", "changesets.html")));
            Assert.True(File.Exists(Path.Combine(tempDir, "recent", "changesets.html")));
            Assert.True(res.GeneratedFiles.Count >= 9);
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void QualityChecksEngine_DetectsViolationsAndRespectsSettingsFile()
    {
        var engine = new QualityChecksEngine();
        var list = engine.ListChecks();
        Assert.True(list.Checks.Count >= 12);

        var log = new DatabaseChangeLog
        {
            FilePath = "db/changelog.xml",
            ChangeSets =
            [
                new ChangeSet
                {
                    Id = "bad",
                    Author = "a",
                    FilePath = "db/changelog.xml",
                    Changes =
                    [
                        new DropTableChange { TableName = "old_tbl" },
                        new DropColumnChange { TableName = "t", ColumnName = "c" },
                        new SqlChange { Sql = "TRUNCATE TABLE logs; GRANT ALL ON users TO public; DROP SCHEMA public;" }
                    ]
                }
            ]
        };

        var result = engine.Run(log, null, new FakeAutoRollbackGenerator());
        Assert.False(result.Passed); // NoDropSchemaWarn is CRITICAL
        Assert.Contains(result.Findings, f => f.CheckShortName == "ChangeRollbackRequired");
        Assert.Contains(result.Findings, f => f.CheckShortName == "ChangeDropTableWarn");
        Assert.Contains(result.Findings, f => f.CheckShortName == "ChangeDropColumnWarn");
        Assert.Contains(result.Findings, f => f.CheckShortName == "ChangeTruncateTableWarn");
        Assert.Contains(result.Findings, f => f.CheckShortName == "SqlGrantWarn");
        Assert.Contains(result.Findings, f => f.CheckShortName == "NoDropSchemaWarn");
        Assert.Contains(result.Findings, f => f.CheckShortName == "ChangesetCommentCheck");

        // Override via settings file: disable NoDropSchemaWarn -> should pass
        var settingsPath = Path.Combine(Path.GetTempPath(), $"dotschema_checks_{Guid.NewGuid():N}.json");
        try
        {
            File.WriteAllText(settingsPath, """{ "NoDropSchemaWarn": { "enabled": false } }""");
            var overridden = engine.Run(log, null, new FakeAutoRollbackGenerator(), settingsFilePath: settingsPath);
            Assert.True(overridden.Passed);
            Assert.DoesNotContain(overridden.Findings, f => f.CheckShortName == "NoDropSchemaWarn");
        }
        finally
        {
            if (File.Exists(settingsPath)) File.Delete(settingsPath);
        }
    }

    [Fact]
    public async Task FlowRunner_ExecutesStages_IfConditions_And_AlwaysRunsEndStage()
    {
        var h = new EngineTestHarness();
        h.Resources.Files["flow.yaml"] = "dummy";
        h.Loader.NextChangeLog = new DatabaseChangeLog
        {
            FilePath = "db/changelog.xml",
            ChangeSets = [new ChangeSet { Id = "1", Author = "a", FilePath = "db/changelog.xml", Changes = [new SqlChange { Sql = "SELECT 1" }] }]
        };
        h.FlowParser.NextFlow = new FlowFile
        {
            FilePath = "flow.yaml",
            Stages =
            [
                new FlowStage
                {
                    Name = "validate-stage",
                    Actions =
                    [
                        new FlowAction { Type = "liquibase", Command = "validate" },
                        new FlowAction { Type = "liquibase", Command = "drop-all", IfCondition = "runDrop == true" }
                    ]
                },
                new FlowStage
                {
                    Name = "deploy-stage",
                    Actions = [new FlowAction { Type = "liquibase", Command = "update" }]
                }
            ],
            EndStage = new FlowStage
            {
                Name = "cleanup",
                Actions = [new FlowAction { Type = "liquibase", Command = "status" }]
            }
        };

        var val = await h.Service.FlowValidateAsync(new FlowRequest(h.Config(), "flow.yaml"));
        Assert.True(val.IsValid);

        var flowRes = await h.Service.FlowAsync(new FlowRequest(
            h.Config() with { ChangeLogProperties = new Dictionary<string, string> { ["runDrop"] = "false" } },
            "flow.yaml"));

        Assert.True(flowRes.Success);
        Assert.Equal(4, flowRes.Outcomes.Count);
        Assert.Contains("Skipped", flowRes.Outcomes[1].Message);
        Assert.Equal("cleanup", flowRes.Outcomes[^1].StageName);
        Assert.Single(h.Connection.HistoryRows);
    }

    [Fact]
    public async Task Validate_Status_Unexpected_DropAll_ExecuteSql_And_ConvertChangeLog()
    {
        var h = new EngineTestHarness();
        h.Resources.Files["exists.sql"] = "SELECT 1;";
        h.Loader.NextChangeLog = new DatabaseChangeLog
        {
            FilePath = "db/changelog.xml",
            ChangeSets =
            [
                new ChangeSet { Id = "dup", Author = "a", FilePath = "db/changelog.xml", Changes = [new SqlChange { Sql = "SELECT 1" }] },
                new ChangeSet { Id = "dup", Author = "a", FilePath = "db/changelog.xml", Changes = [new SqlChange { Sql = "SELECT 2" }] },
                new ChangeSet { Id = "miss", Author = "a", FilePath = "db/changelog.xml", Changes = [new SqlFileChange { Path = "missing.sql" }] }
            ]
        };

        var val = await h.Service.ValidateAsync(h.Config());
        Assert.False(val.IsValid);
        Assert.Contains(val.Errors, e => e.Contains("Duplicate"));
        Assert.Contains(val.Errors, e => e.Contains("missing.sql"));

        h.Connection.ChangeLogTableExists = true;
        h.Connection.HistoryRows.Add(new RanChangeSet { Id = "orphan", Author = "ghost", FileName = "other.xml", OrderExecuted = 1 });
        var unexpected = await h.Service.UnexpectedChangeSetsAsync(new StatusRequest(h.Config()));
        Assert.Equal(1, unexpected.UnexpectedCount);

        var exec = await h.Service.ExecuteSqlAsync(new ExecuteSqlRequest(h.Config(), Sql: "SELECT 1; CREATE TABLE z (id INT);"));
        Assert.True(exec.Success);
        Assert.Equal(2, exec.StatementsExecuted);

        h.Introspector.SnapshotData = new DatabaseSnapshot
        {
            DatabaseProductName = "SQLite",
            DialectName = "sqlite",
            Schemas = [new SchemaSnapshot { Name = "main", Tables = [new TableSnapshot { Name = "z" }], Views = [new ViewSnapshot { Name = "vz" }] }]
        };
        var dropped = await h.Service.DropAllAsync(new DropAllRequest(h.Config()));
        Assert.True(dropped.Success);
        Assert.Contains("2", dropped.Message);

        var outFile = Path.Combine(Path.GetTempPath(), $"dotschema_convert_{Guid.NewGuid():N}.xml");
        try
        {
            var conv = await h.Service.ConvertChangeLogAsync(new ConvertChangeLogRequest(h.Config(), "db/changelog.xml", outFile, "xml"));
            Assert.Equal("xml", conv.Format);
            Assert.True(File.Exists(outFile));
        }
        finally
        {
            if (File.Exists(outFile)) File.Delete(outFile);
        }
    }

    [Fact]
    public async Task FlowValidate_AcceptsDotSchemaType_And_ApplyCredentialsForwardsUsernamePassword()
    {
        var runner = new FlowRunner();
        var flow = new FlowFile
        {
            FilePath = "flow.yaml",
            Stages =
            [
                new FlowStage
                {
                    Name = "main",
                    Actions = [new FlowAction { Type = "dotschema", Command = "validate" }]
                }
            ]
        };
        var val = runner.Validate(flow);
        Assert.True(val.IsValid);

        // Verify OpenConnectionAsync forwards credentials without overriding existing keys or touching offline URLs
        var h = new EngineTestHarness();

        await h.Service.HistoryAsync(h.Config() with { Url = "offline:postgresql?changeLogFile=cl.csv", Dialect = "postgresql", Username = "u", Password = "p" });
        Assert.Equal("offline:postgresql?changeLogFile=cl.csv", h.Connection.ConnectionString);

        await h.Service.HistoryAsync(h.Config() with { Url = "jdbc:postgresql://localhost:5432/app", Dialect = "postgresql", Username = "alice", Password = "s3cr3t" });
        Assert.Equal("jdbc:postgresql://localhost:5432/app?user=alice&password=s3cr3t", h.Connection.ConnectionString);

        await h.Service.HistoryAsync(h.Config() with { Url = "jdbc:postgresql://localhost:5432/app?sslmode=require", Dialect = "postgresql", Username = "u", Password = "p" });
        Assert.Equal("jdbc:postgresql://localhost:5432/app?sslmode=require&user=u&password=p", h.Connection.ConnectionString);

        await h.Service.HistoryAsync(h.Config() with { Url = "jdbc:postgresql://localhost:5432/app?user=existing&password=secret", Dialect = "postgresql", Username = "u", Password = "p" });
        Assert.Equal("jdbc:postgresql://localhost:5432/app?user=existing&password=secret", h.Connection.ConnectionString);

        await h.Service.HistoryAsync(h.Config() with { Url = "jdbc:sqlserver://localhost:1433;databaseName=db", Dialect = "mssql", Username = "sa", Password = "pw" });
        Assert.Equal("jdbc:sqlserver://localhost:1433;databaseName=db;user=sa;password=pw", h.Connection.ConnectionString);

        h.Dialect.Name = "postgresql";
        await h.Service.HistoryAsync(h.Config() with { Url = "Host=localhost;Database=db", Dialect = "postgresql", Username = "u", Password = "p" });
        Assert.Equal("Host=localhost;Database=db;Username=u;Password=p", h.Connection.ConnectionString);

        h.Dialect.Name = "mysql";
        await h.Service.HistoryAsync(h.Config() with { Url = "Server=localhost;Database=db", Dialect = "mysql", Username = "u", Password = "p" });
        Assert.Equal("Server=localhost;Database=db;User Id=u;Password=p", h.Connection.ConnectionString);
    }
}
