using DotSchema.Core.Abstractions;
using DotSchema.Core.Changes;
using DotSchema.Core.Exceptions;
using DotSchema.Core.Model;
using DotSchema.Core.Preconditions;
using DotSchema.Core.Sql;
using Xunit;

namespace DotSchema.Engine.Tests;

public sealed class PerformanceOptimizationsTests
{
    private sealed class SavepointFakeDialect : IDatabaseDialect
    {
        private readonly FakeDialect _inner = new();

        public string Name => _inner.Name;
        public IReadOnlyList<string> Aliases => _inner.Aliases;
        public string DefaultSchemaName => _inner.DefaultSchemaName;
        public bool SupportsDdlTransactions => true;
        public bool SupportsSchemas => false;
        public bool SupportsSequences => false;
        public bool SupportsSavepoints => true;
        public string ReleaseSqlOverride { get; set; } = "RELEASE SAVEPOINT ";
        public int MaxBatchInsertRows { get; set; } = 250;
        public bool SupportsNativeUpsert { get; set; } = true;

        public string QuoteIdentifier(string identifier, ObjectQuotingStrategy strategy = ObjectQuotingStrategy.Legacy) =>
            _inner.QuoteIdentifier(identifier, strategy);

        public string FormatTableName(string? catalogName, string? schemaName, string tableName, ObjectQuotingStrategy strategy = ObjectQuotingStrategy.Legacy) =>
            _inner.FormatTableName(catalogName, schemaName, tableName, strategy);

        public string MapDataType(string genericType) => _inner.MapDataType(genericType);

        public string FormatLiteral(object? value, LoadDataColumnType? columnType = null) =>
            _inner.FormatLiteral(value, columnType);

        public IReadOnlyList<SqlStatement> GenerateSql(ChangeBase change, SqlGenerationContext context) =>
            _inner.GenerateSql(change, context);

        public IReadOnlyList<SqlStatement> GenerateCreateChangeLogTableSql(string tableName, string? schemaName) =>
            _inner.GenerateCreateChangeLogTableSql(tableName, schemaName);

        public IReadOnlyList<SqlStatement> GenerateCreateChangeLogLockTableSql(string lockTableName, string? schemaName) =>
            _inner.GenerateCreateChangeLogLockTableSql(lockTableName, schemaName);

        public string GetCurrentTimestampExpression() => _inner.GetCurrentTimestampExpression();
        public string GetCurrentUserQuery() => _inner.GetCurrentUserQuery();

        public string GenerateSavepointSql(string savepointName) => $"SAVEPOINT {savepointName}";
        public string GenerateReleaseSavepointSql(string savepointName) =>
            string.IsNullOrEmpty(ReleaseSqlOverride) ? string.Empty : $"{ReleaseSqlOverride}{savepointName}";
        public string GenerateRollbackToSavepointSql(string savepointName) => $"ROLLBACK TO SAVEPOINT {savepointName}";

        public string? GenerateUpsertSql(
            string qualifiedTable,
            IReadOnlyList<string> allQuotedColumns,
            IReadOnlyList<string> pkQuotedColumns,
            IReadOnlyList<string> updateQuotedColumns,
            IReadOnlyList<string> valuePlaceholders)
        {
            var cols = string.Join(", ", allQuotedColumns);
            var vals = string.Join(", ", valuePlaceholders);
            var pks = string.Join(", ", pkQuotedColumns);
            if (updateQuotedColumns.Count == 0)
            {
                return $"INSERT INTO {qualifiedTable} ({cols}) VALUES ({vals}) ON CONFLICT ({pks}) DO NOTHING";
            }

            var updates = string.Join(", ", updateQuotedColumns.Select(c => $"{c} = EXCLUDED.{c}"));
            return $"INSERT INTO {qualifiedTable} ({cols}) VALUES ({vals}) ON CONFLICT ({pks}) DO UPDATE SET {updates}";
        }
    }

    private sealed class BatchRecordingConnection : IDatabaseConnection
    {
        public FakeDatabaseConnection Inner { get; } = new();
        public List<int> BatchSizes { get; } = [];
        public List<(string Sql, List<IReadOnlyList<SqlParameterValue>> ParamSets)> ParameterizedBatches { get; } = [];

        public string DialectName => Inner.DialectName;
        public string ConnectionString { get => Inner.ConnectionString; set => Inner.ConnectionString = value; }
        public string? DatabaseProductName => Inner.DatabaseProductName;
        public string? DatabaseProductVersion => Inner.DatabaseProductVersion;

        public Task OpenAsync(CancellationToken ct = default) => Inner.OpenAsync(ct);
        public Task<IDatabaseTransaction> BeginTransactionAsync(CancellationToken ct = default) => Inner.BeginTransactionAsync(ct);
        public Task<int> ExecuteNonQueryAsync(string sql, IReadOnlyList<SqlParameterValue>? parameters = null, IDatabaseTransaction? transaction = null, CancellationToken ct = default) =>
            Inner.ExecuteNonQueryAsync(sql, parameters, transaction, ct);
        public Task<object?> ExecuteScalarAsync(string sql, IReadOnlyList<SqlParameterValue>? parameters = null, IDatabaseTransaction? transaction = null, CancellationToken ct = default) =>
            Inner.ExecuteScalarAsync(sql, parameters, transaction, ct);
        public Task<QueryResult> ExecuteQueryAsync(string sql, IReadOnlyList<SqlParameterValue>? parameters = null, IDatabaseTransaction? transaction = null, CancellationToken ct = default) =>
            Inner.ExecuteQueryAsync(sql, parameters, transaction, ct);

        public async Task<int> ExecuteBatchNonQueryAsync(
            IReadOnlyList<SqlStatement> statements,
            IDatabaseTransaction? transaction = null,
            CancellationToken ct = default)
        {
            BatchSizes.Add(statements.Count);
            var total = 0;
            foreach (var stmt in statements)
            {
                total += await Inner.ExecuteNonQueryAsync(stmt.Sql, stmt.Parameters, transaction, ct);
            }

            return total;
        }

        public Task<int> ExecuteParameterizedBatchAsync(
            string sql,
            IReadOnlyList<IReadOnlyList<SqlParameterValue>> parameterSets,
            IDatabaseTransaction? transaction = null,
            CancellationToken ct = default)
        {
            ParameterizedBatches.Add((sql, [.. parameterSets]));
            return Task.FromResult(parameterSets.Count);
        }

        public void Dispose() => Inner.Dispose();
        public ValueTask DisposeAsync() => Inner.DisposeAsync();
    }

    private sealed class OptHarness
    {
        public BatchRecordingConnection Connection { get; } = new();
        public SavepointFakeDialect Dialect { get; } = new();
        public FakeIntrospector Introspector { get; }
        public FakeResourceAccessor Resources { get; } = new();
        public FakeChangeLogLoader Loader { get; } = new();
        public IDotSchemaService Service { get; }

        public OptHarness()
        {
            Introspector = new FakeIntrospector(Connection.Inner);
            var parsers = new ParserServices(
                Resources,
                [],
                Loader,
                new FakeSerializerRegistry(new FakeSerializer()),
                new FakeCsvReader(),
                new FakePropertiesFileParser(),
                new FakeFlowFileParser());
            var dialects = new DialectServices(
                new SingleDialectRegistry(Dialect),
                new SingleDriverRegistry(Connection),
                new FakeIntrospectorRegistry(Introspector),
                new FakeAutoRollbackGenerator());
            Service = DotSchemaEngineFactory.Create(parsers, dialects);
        }

        public DotSchemaConfiguration Config() => new()
        {
            Url = "Data Source=:memory:",
            Dialect = "sqlite",
            ChangeLogFile = "db/changelog.xml",
            LockWaitTimeSeconds = 1,
            LockPollRateSeconds = 0
        };
    }

    private sealed class SingleDialectRegistry(IDatabaseDialect dialect) : IDatabaseDialectRegistry
    {
        public IReadOnlyList<string> SupportedDialects => [dialect.Name];
        public IDatabaseDialect GetByName(string name) => dialect;
        public bool TryGetByName(string name, out IDatabaseDialect? d)
        {
            d = dialect;
            return true;
        }
        public IDatabaseDialect DetectFromConnectionString(string connectionString) => dialect;
    }

    private sealed class SingleDriverRegistry(IDatabaseConnection conn) : IDatabaseDriverRegistry, IDatabaseDriver
    {
        public string DialectName => conn.DialectName;
        public bool CanHandle(string connectionString) => true;
        public IDatabaseConnection CreateConnection(string connectionString) => conn;
        public IDatabaseDriver GetDriver(string connectionString, string? explicitDialect = null) => this;
        public bool TryGetDriver(string connectionString, string? explicitDialect, out IDatabaseDriver? d)
        {
            d = this;
            return true;
        }
    }

    [Fact]
    public async Task SavepointCoalescing_UsesSingleOuterTx_SkipsRedundantMaxOrder_AndHandlesRunInTransactionFalse()
    {
        var h = new OptHarness();
        h.Loader.NextChangeLog = new DatabaseChangeLog
        {
            FilePath = "db/changelog.xml",
            ChangeSets =
            [
                new ChangeSet { Id = "1", Author = "a", FilePath = "db/changelog.xml", Changes = [new SqlChange { Sql = "SELECT 1" }] },
                new ChangeSet { Id = "2", Author = "a", FilePath = "db/changelog.xml", Changes = [new SqlChange { Sql = "SELECT 2" }] },
                new ChangeSet { Id = "3", Author = "a", FilePath = "db/changelog.xml", RunInTransaction = false, Changes = [new SqlChange { Sql = "SELECT 3" }] },
                new ChangeSet { Id = "4", Author = "a", FilePath = "db/changelog.xml", Changes = [new SqlChange { Sql = "SELECT 4" }] },
                new ChangeSet { Id = "5", Author = "a", FilePath = "db/changelog.xml", Changes = [new SqlChange { Sql = "SELECT 5" }] }
            ]
        };

        var res = await h.Service.UpdateAsync(new UpdateRequest(h.Config()));

        Assert.True(res.Success);
        Assert.Equal(5, res.ExecutedChangeSets.Count);
        Assert.Equal(2, h.Connection.Inner.Transactions.Count); // [1,2] and [4,5]
        Assert.All(h.Connection.Inner.Transactions, tx => Assert.True(tx.Committed));
        Assert.DoesNotContain(h.Connection.Inner.ExecutedSql, s => s.Contains("MAX(", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(4, h.Connection.Inner.ExecutedSql.Count(s => s.StartsWith("SAVEPOINT ", StringComparison.Ordinal)));
        Assert.Equal(4, h.Connection.Inner.ExecutedSql.Count(s => s.StartsWith("RELEASE SAVEPOINT ", StringComparison.Ordinal)));
        Assert.Equal([1, 2, 3, 4, 5], h.Connection.Inner.HistoryRows.Select(r => r.OrderExecuted));
    }

    [Fact]
    public async Task SavepointCoalescing_HandlesFailure_WithFailOnErrorTrueAndFalse_AndEmptyReleaseSql()
    {
        var h = new OptHarness();
        h.Dialect.ReleaseSqlOverride = string.Empty; // MSSQL / Oracle behavior
        h.Connection.Inner.NonQueryInterceptor = sql =>
            sql.Contains("BOOM", StringComparison.Ordinal) ? throw new InvalidOperationException("boom") : null;

        // Case 1: failOnError=false continues in the same outer tx after savepoint rollback
        h.Loader.NextChangeLog = new DatabaseChangeLog
        {
            FilePath = "db/changelog.xml",
            ChangeSets =
            [
                new ChangeSet { Id = "ok1", Author = "a", FilePath = "db/changelog.xml", Changes = [new SqlChange { Sql = "SELECT 1" }] },
                new ChangeSet { Id = "bad", Author = "a", FilePath = "db/changelog.xml", FailOnError = false, Changes = [new SqlChange { Sql = "BOOM" }] },
                new ChangeSet { Id = "ok2", Author = "a", FilePath = "db/changelog.xml", Changes = [new SqlChange { Sql = "SELECT 2" }] }
            ]
        };

        var softRes = await h.Service.UpdateAsync(new UpdateRequest(h.Config()));
        Assert.Equal(2, softRes.ExecutedChangeSets.Count);
        Assert.Single(softRes.SkippedChangeSets);
        Assert.Equal(ExecType.Failed, softRes.SkippedChangeSets[0].ExecType);
        Assert.Single(h.Connection.Inner.Transactions);
        Assert.True(h.Connection.Inner.Transactions[0].Committed);
        Assert.Contains(h.Connection.Inner.ExecutedSql, s => s.StartsWith("ROLLBACK TO SAVEPOINT ", StringComparison.Ordinal));
        Assert.DoesNotContain(h.Connection.Inner.ExecutedSql, s => s.StartsWith("RELEASE SAVEPOINT ", StringComparison.Ordinal));

        // Case 2: failOnError=true rolls back failed changeset savepoint, commits outer tx so previous changesets persist, and throws
        var h2 = new OptHarness();
        h2.Connection.Inner.NonQueryInterceptor = sql =>
            sql.Contains("BOOM", StringComparison.Ordinal) ? throw new InvalidOperationException("boom") : null;
        h2.Loader.NextChangeLog = new DatabaseChangeLog
        {
            FilePath = "db/changelog.xml",
            ChangeSets =
            [
                new ChangeSet { Id = "prev", Author = "a", FilePath = "db/changelog.xml", Changes = [new SqlChange { Sql = "SELECT 1" }] },
                new ChangeSet { Id = "fail", Author = "a", FilePath = "db/changelog.xml", FailOnError = true, Changes = [new SqlChange { Sql = "BOOM" }] },
                new ChangeSet { Id = "after", Author = "a", FilePath = "db/changelog.xml", Changes = [new SqlChange { Sql = "SELECT 3" }] }
            ]
        };

        await Assert.ThrowsAsync<DatabaseExecutionException>(() => h2.Service.UpdateAsync(new UpdateRequest(h2.Config())));
        Assert.Single(h2.Connection.Inner.Transactions);
        Assert.True(h2.Connection.Inner.Transactions[0].Committed);
        Assert.False(h2.Connection.Inner.Transactions[0].RolledBack);
        Assert.Contains(h2.Connection.Inner.ExecutedSql, s => s.StartsWith("ROLLBACK TO SAVEPOINT ", StringComparison.Ordinal));
    }

    [Fact]
    public async Task SavepointCoalescing_FlushesOuterTxBeforePreconditionEvaluation()
    {
        var h = new OptHarness();
        h.Loader.NextChangeLog = new DatabaseChangeLog
        {
            FilePath = "db/changelog.xml",
            ChangeSets =
            [
                new ChangeSet { Id = "1", Author = "a", FilePath = "db/changelog.xml", Changes = [new SqlChange { Sql = "SELECT 1" }] },
                new ChangeSet
                {
                    Id = "2",
                    Author = "a",
                    FilePath = "db/changelog.xml",
                    Preconditions = new PreconditionSet
                    {
                        Preconditions = [new ChangeSetExecutedPrecondition { Id = "1", Author = "a", ChangeLogFile = "db/changelog.xml" }]
                    },
                    Changes = [new SqlChange { Sql = "SELECT 2" }]
                }
            ]
        };

        var res = await h.Service.UpdateAsync(new UpdateRequest(h.Config()));
        Assert.Equal(2, res.ExecutedChangeSets.Count);
        Assert.Equal(2, h.Connection.Inner.Transactions.Count);
        Assert.All(h.Connection.Inner.Transactions, tx => Assert.True(tx.Committed));
    }

    [Fact]
    public async Task LoadData_UsesMultiRowBatchedInsert_AndLoadUpdateData_UsesNativeParameterizedUpsert()
    {
        var h = new OptHarness();
        h.Dialect.MaxBatchInsertRows = 2; // Force chunking over 5 rows -> 2 + 2 + 1
        h.Resources.Files["db/rows.csv"] = string.Join('\n',
        [
            "id,name,score,active,skipme",
            "1,Alice,10.5,true,x",
            "2,Bob,20,false,y",
            "3,NULL,30,1,z",
            "4,Dave,40,yes,w",
            "5,O'Reilly,50,0,q"
        ]);

        h.Loader.NextChangeLog = new DatabaseChangeLog
        {
            FilePath = "db/changelog.xml",
            ChangeSets =
            [
                new ChangeSet
                {
                    Id = "load1",
                    Author = "a",
                    FilePath = "db/changelog.xml",
                    Changes =
                    [
                        new LoadDataChange
                        {
                            TableName = "items",
                            File = "rows.csv",
                            RelativeToChangelogFile = true,
                            Columns =
                            [
                                new LoadDataColumnConfig { Header = "id", Type = LoadDataColumnType.Numeric },
                                new LoadDataColumnConfig { Header = "name", Type = LoadDataColumnType.String },
                                new LoadDataColumnConfig { Header = "score", Type = LoadDataColumnType.Numeric },
                                new LoadDataColumnConfig { Header = "active", Type = LoadDataColumnType.Boolean },
                                new LoadDataColumnConfig { Header = "skipme", Type = LoadDataColumnType.Skip }
                            ]
                        },
                        new LoadUpdateDataChange
                        {
                            TableName = "items",
                            File = "rows.csv",
                            RelativeToChangelogFile = true,
                            PrimaryKey = "id",
                            Columns =
                            [
                                new LoadDataColumnConfig { Header = "id", Type = LoadDataColumnType.Numeric },
                                new LoadDataColumnConfig { Header = "name", Type = LoadDataColumnType.String },
                                new LoadDataColumnConfig { Header = "score", Type = LoadDataColumnType.Numeric },
                                new LoadDataColumnConfig { Header = "active", Type = LoadDataColumnType.Boolean },
                                new LoadDataColumnConfig { Header = "skipme", Type = LoadDataColumnType.Skip }
                            ]
                        }
                    ]
                }
            ]
        };

        var res = await h.Service.UpdateAsync(new UpdateRequest(h.Config()));
        Assert.True(res.Success);

        var insertStmts = h.Connection.Inner.ExecutedSql
            .Where(s => s.StartsWith("INSERT INTO \"items\"", StringComparison.Ordinal))
            .ToList();
        Assert.Equal(3, insertStmts.Count);
        Assert.Contains("(1, 'Alice', 10.5, 1), (2, 'Bob', 20, 0)", insertStmts[0]);
        Assert.Contains("(3, NULL, 30, 1), (4, 'Dave', 40, 1)", insertStmts[1]);
        Assert.Contains("(5, 'O''Reilly', 50, 0)", insertStmts[2]);

        Assert.Single(h.Connection.ParameterizedBatches);
        var (upsertSql, paramSets) = h.Connection.ParameterizedBatches[0];
        Assert.Contains("ON CONFLICT (\"id\") DO UPDATE SET", upsertSql);
        Assert.Equal(5, paramSets.Count);
        Assert.Equal(1L, paramSets[0][0].Value);
        Assert.Equal("Alice", paramSets[0][1].Value);
        Assert.Equal(10.5d, paramSets[0][2].Value);
        Assert.Equal(true, paramSets[0][3].Value);
        Assert.Null(paramSets[2][1].Value);
    }

    [Fact]
    public async Task LoadData_FallsBackToSingleRowWhenModifySqlPresent_AndLoadUpdateDataFallsBackForOnlyUpdate()
    {
        var h = new OptHarness();
        h.Dialect.MaxBatchInsertRows = 250;
        h.Resources.Files["db/rows.csv"] = "id,name\n1,Alice\n2,Bob";
        h.Connection.Inner.ScalarInterceptor = sql => sql.Contains("SELECT COUNT(*)", StringComparison.OrdinalIgnoreCase) && sql.Contains("\"items\"") ? 1L : null;

        h.Loader.NextChangeLog = new DatabaseChangeLog
        {
            FilePath = "db/changelog.xml",
            ChangeSets =
            [
                new ChangeSet
                {
                    Id = "mod1",
                    Author = "a",
                    FilePath = "db/changelog.xml",
                    ModifySqlRules = [new ModifySqlRule { Mode = ModifySqlMode.Append, Value = " /*m*/" }],
                    Changes =
                    [
                        new LoadDataChange
                        {
                            TableName = "items",
                            File = "rows.csv",
                            RelativeToChangelogFile = true,
                            Columns =
                            [
                                new LoadDataColumnConfig { Header = "id", Type = LoadDataColumnType.Numeric },
                                new LoadDataColumnConfig { Header = "name", Type = LoadDataColumnType.String }
                            ]
                        }
                    ]
                },
                new ChangeSet
                {
                    Id = "onlyupd",
                    Author = "a",
                    FilePath = "db/changelog.xml",
                    Changes =
                    [
                        new LoadUpdateDataChange
                        {
                            TableName = "items",
                            File = "rows.csv",
                            RelativeToChangelogFile = true,
                            PrimaryKey = "id",
                            OnlyUpdate = true,
                            Columns =
                            [
                                new LoadDataColumnConfig { Header = "id", Type = LoadDataColumnType.Numeric },
                                new LoadDataColumnConfig { Header = "name", Type = LoadDataColumnType.String }
                            ]
                        }
                    ]
                }
            ]
        };

        var res = await h.Service.UpdateAsync(new UpdateRequest(h.Config()));
        Assert.True(res.Success);
        Assert.Equal(2, h.Connection.Inner.ExecutedSql.Count(s => s.StartsWith("INSERT INTO \"items\"", StringComparison.Ordinal) && s.EndsWith(" /*m*/", StringComparison.Ordinal)));
        Assert.Empty(h.Connection.ParameterizedBatches);
        Assert.Equal(2, h.Connection.Inner.ExecutedSql.Count(s => s.StartsWith("UPDATE \"items\" SET \"name\" =", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task PreconditionEvaluator_RanChangeSetsByKey_EnforcesExactIdAuthorOrdinalMatch()
    {
        var h = new EngineTestHarness();
        var ran = new RanChangeSet { Id = "Cs1", Author = "Alice", FileName = "db/init.xml" };
        var ctx = new PreconditionEvaluationContext
        {
            Connection = h.Connection,
            Dialect = h.Dialect,
            Introspector = h.Introspector,
            RanChangeSets = [ran],
            RanChangeSetsByKey = new Dictionary<string, RanChangeSet>(StringComparer.OrdinalIgnoreCase) { [ran.Key] = ran },
            Config = h.Config()
        };

        var evaluator = new PreconditionEvaluator();

        // Case-insensitive filename match succeeds when id/author match exact casing
        var matchSet = new PreconditionSet
        {
            OnFail = PreconditionOnFail.Continue,
            Preconditions = [new ChangeSetExecutedPrecondition { Id = "Cs1", Author = "Alice", ChangeLogFile = "DB/INIT.XML" }]
        };
        Assert.Equal(PreconditionDisposition.Proceed, (await evaluator.EvaluateAsync(matchSet, ctx)).Disposition);

        // Wrong casing in Id must NOT match (Ordinal semantics)
        var wrongCase = new PreconditionSet
        {
            OnFail = PreconditionOnFail.Continue,
            Preconditions = [new ChangeSetExecutedPrecondition { Id = "cs1", Author = "Alice", ChangeLogFile = "db/init.xml" }]
        };
        Assert.Equal(PreconditionDisposition.Skip, (await evaluator.EvaluateAsync(wrongCase, ctx)).Disposition);
    }

    [Fact]
    public void QualityChecksEngine_CustomNamingPattern_WorksAndIsCached()
    {
        var engine = new QualityChecksEngine();
        var settingsPath = Path.Combine(Path.GetTempPath(), $"dotschema_naming_{Guid.NewGuid():N}.json");
        try
        {
            File.WriteAllText(settingsPath, """{ "ObjectNameMustMatch": { "pattern": "^tbl_[a-z]+$" } }""");
            var log = new DatabaseChangeLog
            {
                FilePath = "db/changelog.xml",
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
                                TableName = "bad_name",
                                Columns = [new ColumnConfig { Name = "id", Type = "INT" }]
                            }
                        ]
                    }
                ]
            };

            var r1 = engine.Run(log, null, new FakeAutoRollbackGenerator(), settingsFilePath: settingsPath);
            var r2 = engine.Run(log, null, new FakeAutoRollbackGenerator(), settingsFilePath: settingsPath);
            Assert.Contains(r1.Findings, f => f.CheckShortName == "ObjectNameMustMatch" && f.ObjectName == "bad_name");
            Assert.Equal(r1.Findings.Count, r2.Findings.Count);
        }
        finally
        {
            if (File.Exists(settingsPath)) File.Delete(settingsPath);
        }
    }
}
