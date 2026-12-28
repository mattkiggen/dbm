using System.Text.Json;
using DotSchema.Core.Abstractions;
using DotSchema.Core.Changes;
using DotSchema.Core.Model;
using DotSchema.Core.Preconditions;
using DotSchema.Core.Serialization;
using DotSchema.Core.Snapshot;
using Xunit;

namespace DotSchema.Core.Tests;

public sealed class SerializationAndModelsTests
{
    [Fact]
    public void DotSchemaJsonContext_RoundTripsSnapshotAndReportsWithoutReflection()
    {
        var snapshot = new DatabaseSnapshot
        {
            DatabaseProductName = "SQLite",
            DatabaseProductVersion = "3.47.0",
            DialectName = "sqlite",
            DefaultSchemaName = "main",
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
                            SchemaName = "main",
                            Columns =
                            [
                                new ColumnSnapshot { Name = "id", DataType = "INTEGER", Nullable = false, AutoIncrement = true, OrdinalPosition = 1 },
                                new ColumnSnapshot { Name = "email", DataType = "TEXT", Nullable = false, OrdinalPosition = 2 }
                            ],
                            PrimaryKey = new PrimaryKeySnapshot { Name = "pk_users", TableName = "users", ColumnNames = ["id"] },
                            Indexes = [new IndexSnapshot { Name = "idx_users_email", TableName = "users", Unique = true, ColumnNames = ["email"] }]
                        }
                    ]
                }
            ]
        };

        var json = JsonSerializer.Serialize(snapshot, DotSchemaJsonContext.Default.DatabaseSnapshot);
        Assert.Contains("\"databaseProductName\": \"SQLite\"", json);
        var roundTripped = JsonSerializer.Deserialize(json, DotSchemaJsonContext.Default.DatabaseSnapshot);
        Assert.NotNull(roundTripped);
        Assert.Equal("SQLite", roundTripped.DatabaseProductName);
        Assert.Single(roundTripped.Schemas);
        Assert.Equal("users", roundTripped.Schemas[0].Tables[0].Name);

        var diff = new DiffResult
        {
            ReferenceDatabase = "ref.db",
            TargetDatabase = "target.db",
            Changes =
            [
                new DiffObjectChange
                {
                    ObjectType = "table",
                    ObjectName = "audit_log",
                    Kind = DiffChangeKind.Missing,
                    Details = new Dictionary<string, string> { ["columns"] = "3" }
                }
            ]
        };

        var diffJson = JsonSerializer.Serialize(diff, DotSchemaJsonContext.Default.DiffResult);
        Assert.Contains("\"kind\": \"Missing\"", diffJson);
        var diffRoundTripped = JsonSerializer.Deserialize(diffJson, DotSchemaJsonContext.Default.DiffResult);
        Assert.NotNull(diffRoundTripped);
        Assert.False(diffRoundTripped.AreEqual);

        var history = new HistoryResult(
        [
            new RanChangeSet
            {
                Id = "1",
                Author = "dev",
                FileName = "db.changelog.xml",
                OrderExecuted = 1,
                ExecType = ExecType.Executed,
                Md5Sum = "9:0123456789abcdef0123456789abcdef",
                DateExecuted = DateTimeOffset.UtcNow
            }
        ]);
        var historyJson = JsonSerializer.Serialize(history, DotSchemaJsonContext.Default.HistoryResult);
        Assert.Contains("\"execType\": \"Executed\"", historyJson);

        var checks = new ChecksRunResult(
            Passed: false,
            TotalChecksExecuted: 5,
            Findings: [new PolicyCheckFinding("SqlGrantWarn", "MAJOR", "Avoid GRANT in migration", "db.xml::1::dev")]);
        var checksJson = JsonSerializer.Serialize(checks, DotSchemaJsonContext.Default.ChecksRunResult);
        Assert.Contains("SqlGrantWarn", checksJson);
    }

    [Fact]
    public void AllChangeTypes_HaveUniqueNamesAndCanonicalSerialization()
    {
        ChangeBase[] allChanges =
        [
            new CreateTableChange { TableName = "t" },
            new DropTableChange { TableName = "t" },
            new RenameTableChange { OldTableName = "t", NewTableName = "t2" },
            new SetTableRemarksChange { TableName = "t", Remarks = "r" },
            new AddColumnChange { TableName = "t" },
            new DropColumnChange { TableName = "t", ColumnName = "c" },
            new RenameColumnChange { TableName = "t", OldColumnName = "c", NewColumnName = "c2" },
            new ModifyDataTypeChange { TableName = "t", ColumnName = "c", NewDataType = "TEXT" },
            new AddAutoIncrementChange { TableName = "t", ColumnName = "id" },
            new AddDefaultValueChange { TableName = "t", ColumnName = "c", DefaultValue = "x" },
            new DropDefaultValueChange { TableName = "t", ColumnName = "c" },
            new AddNotNullConstraintChange { TableName = "t", ColumnName = "c" },
            new DropNotNullConstraintChange { TableName = "t", ColumnName = "c" },
            new SetColumnRemarksChange { TableName = "t", ColumnName = "c", Remarks = "r" },
            new MergeColumnsChange { TableName = "t", Column1Name = "a", Column2Name = "b", FinalColumnName = "ab", FinalColumnType = "TEXT" },
            new AddPrimaryKeyChange { TableName = "t", ColumnNames = "id" },
            new DropPrimaryKeyChange { TableName = "t" },
            new AddForeignKeyConstraintChange { BaseTableName = "t", BaseColumnNames = "uid", ConstraintName = "fk", ReferencedTableName = "u", ReferencedColumnNames = "id" },
            new DropForeignKeyConstraintChange { BaseTableName = "t", ConstraintName = "fk" },
            new DropAllForeignKeyConstraintsChange { BaseTableName = "t" },
            new AddUniqueConstraintChange { TableName = "t", ColumnNames = "c" },
            new DropUniqueConstraintChange { TableName = "t", ConstraintName = "uq" },
            new AddCheckConstraintChange { TableName = "t", ConstraintName = "ck", ConstraintBody = "id > 0" },
            new DropCheckConstraintChange { TableName = "t", ConstraintName = "ck" },
            new CreateIndexChange { TableName = "t", IndexName = "idx" },
            new DropIndexChange { IndexName = "idx" },
            new CreateViewChange { ViewName = "v", SelectQuery = "SELECT 1" },
            new DropViewChange { ViewName = "v" },
            new RenameViewChange { OldViewName = "v", NewViewName = "v2" },
            new CreateSequenceChange { SequenceName = "seq" },
            new DropSequenceChange { SequenceName = "seq" },
            new AlterSequenceChange { SequenceName = "seq", IncrementBy = 2 },
            new RenameSequenceChange { OldSequenceName = "seq", NewSequenceName = "seq2" },
            new CreateProcedureChange { ProcedureName = "p", ProcedureText = "BEGIN NULL; END;" },
            new DropProcedureChange { ProcedureName = "p" },
            new CreateTriggerChange { TriggerName = "tr", TriggerBody = "CREATE TRIGGER tr ..." },
            new DropTriggerChange { TriggerName = "tr" },
            new CreateFunctionChange { FunctionName = "fn", FunctionBody = "CREATE FUNCTION fn ..." },
            new DropFunctionChange { FunctionName = "fn" },
            new CreatePackageChange { PackageName = "pkg", PackageText = "CREATE PACKAGE pkg ..." },
            new CreatePackageBodyChange { PackageName = "pkg", PackageBodyText = "CREATE PACKAGE BODY pkg ..." },
            new DropPackageChange { PackageName = "pkg" },
            new DropPackageBodyChange { PackageName = "pkg" },
            new InsertChange { TableName = "t" },
            new UpdateChange { TableName = "t" },
            new DeleteChange { TableName = "t" },
            new LoadDataChange { TableName = "t", File = "data.csv" },
            new LoadUpdateDataChange { TableName = "t", File = "data.csv", PrimaryKey = "id" },
            new SqlChange { Sql = "SELECT 1" },
            new SqlFileChange { Path = "init.sql" },
            new EmptyChange(),
            new StopChange { Message = "halt" },
            new OutputChange { Message = "hello" },
            new TagDatabaseChange { Tag = "v1.0" },
            new ExecuteCommandChange { Executable = "echo", Args = ["hi"] },
            new CustomChange { ClassName = "MyCustom" },
            new AddLookupTableChange { ExistingTableName = "t", ExistingColumnName = "c", NewTableName = "l", NewColumnName = "name" }
        ];

        Assert.Equal(57, allChanges.Length);
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var change in allChanges)
        {
            Assert.True(names.Add(change.ChangeName), $"Duplicate ChangeName: {change.ChangeName}");
            var canonical = change.CanonicalSerialize();
            Assert.StartsWith(change.ChangeName + "{", canonical, StringComparison.Ordinal);
            Assert.EndsWith("}", canonical, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void AllPreconditionTypes_AndHelpersWorkCorrectly()
    {
        PreconditionBase[] preconditions =
        [
            new AndPrecondition(),
            new OrPrecondition(),
            new NotPrecondition(),
            new DbmsPrecondition { Type = "sqlite" },
            new RunningAsPrecondition { Username = "sa" },
            new ChangeSetExecutedPrecondition { Id = "1", Author = "a", ChangeLogFile = "c.xml" },
            new ChangeLogPropertyDefinedPrecondition { Property = "env", Value = "prod" },
            new TableExistsPrecondition { TableName = "users" },
            new ColumnExistsPrecondition { TableName = "users", ColumnName = "id" },
            new IndexExistsPrecondition { IndexName = "idx_u" },
            new ViewExistsPrecondition { ViewName = "v_users" },
            new ForeignKeyConstraintExistsPrecondition { ForeignKeyName = "fk_1" },
            new PrimaryKeyExistsPrecondition { TableName = "users" },
            new UniqueConstraintExistsPrecondition { ConstraintName = "uq_1" },
            new SequenceExistsPrecondition { SequenceName = "seq_1" },
            new RowCountPrecondition { TableName = "users", ExpectedRows = 0 },
            new TableIsEmptyPrecondition { TableName = "users" },
            new SqlCheckPrecondition { ExpectedResult = "1", Sql = "SELECT 1" },
            new ExpectedQuotingStrategyPrecondition { Strategy = ObjectQuotingStrategy.QuoteAllObjects },
            new CustomPrecondition { ClassName = "MyCheck" }
        ];

        Assert.Equal(20, preconditions.Length);
        Assert.Equal(20, preconditions.Select(p => p.Name).Distinct(StringComparer.Ordinal).Count());

        Assert.Equal(DiffTypes.Tables | DiffTypes.Indexes, DiffTypesParser.Parse("tables, indexes"));
        Assert.Equal(ExecType.MarkRan, ExecTypeExtensions.ParseExecType("MARK_RAN"));
        Assert.Equal("MARK_RAN", ExecType.MarkRan.ToLiquibaseString());

        var qr = new QueryResult(["ID", "NAME", "ACTIVE"], [[42L, "alice", 1]]);
        Assert.Equal(42, qr.GetInt32(0, "id"));
        Assert.Equal(42L, qr.GetInt64(0, "id"));
        Assert.Equal("alice", qr.GetString(0, "name"));
        Assert.True(qr.GetBoolean(0, "active"));

        // Wide result (>4 columns) uses lazy O(1) dictionary index and preserves equality
        var cols = new[] { "C0", "C1", "C2", "C3", "C4", "c4", "NAME" };
        var rows = new[] { new object?[] { 0, 1, 2, 3, "first", "second", "bob" } };
        var wide1 = new QueryResult(cols, rows);
        var wide2 = new QueryResult(cols, rows);
        Assert.Equal(4, wide1.GetColumnIndex("c4")); // first-match wins
        Assert.Equal("first", wide1.GetString(0, "C4"));
        Assert.Equal("bob", wide1.GetString(0, "name"));
        Assert.Equal(-1, wide1.GetColumnIndex("missing"));
        Assert.Equal(wide1, wide2); // cached index map does not affect equality
        Assert.Equal(wide1.GetHashCode(), wide2.GetHashCode());
    }
}
