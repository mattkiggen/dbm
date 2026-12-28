using DotSchema.Core.Changes;
using DotSchema.Core.Exceptions;
using DotSchema.Core.Model;
using DotSchema.Core.Preconditions;
using DotSchema.Parsers.Sql;
using Xunit;

namespace DotSchema.Parsers.Tests;

public sealed class FormattedSqlParserAndSerializerTests
{
    private readonly FormattedSqlChangeLogParser _parser = new();
    private readonly FormattedSqlChangeLogSerializer _serializer = new();

    [Fact]
    public void Parse_FullFormattedSqlFeatures()
    {
        const string sql = """
            --liquibase formatted sql
            --logicalFilePath:migrations/init.sql
            --changeset alice:001 contextFilter:"dev and test" labels:core,v1 dbms:sqlite runOnChange:true runAlways:true failOnError:false runInTransaction:false runOrder:last splitStatements:false stripComments:true endDelimiter:GO logicalFilePath:custom.sql ignoreLines:1
            THIS LINE SHOULD BE IGNORED
            --comment Initial schema
            --validCheckSum: 9:1234567890abcdef
            --preconditions onFail:MARK_RAN onError:WARN onSqlOutput:TEST
            --precondition-sql-check expectedResult:0 SELECT COUNT(*) FROM sqlite_master WHERE name='users'
            --precondition-table-exists tableName:audit schemaName:main
            CREATE TABLE users (id INTEGER PRIMARY KEY);
            --rollback DROP TABLE users;

            --changeset bob:002
            --rollback-sql-file path:undo/002.sql relativeToChangelogFile:true
            CREATE INDEX idx_u ON users(id);

            --changeset carol:003
            --rollback empty
            SELECT 1;
            """;

        var log = _parser.Parse("init.sql", sql);
        Assert.Equal("migrations/init.sql", log.LogicalFilePath);
        Assert.Equal(3, log.ChangeSets.Count);

        var cs1 = log.ChangeSets[0];
        Assert.Equal("001", cs1.Id);
        Assert.Equal("alice", cs1.Author);
        Assert.Equal("dev and test", cs1.Context);
        Assert.Equal("core,v1", cs1.Labels);
        Assert.Equal("sqlite", cs1.Dbms);
        Assert.True(cs1.RunOnChange);
        Assert.True(cs1.RunAlways);
        Assert.False(cs1.FailOnError);
        Assert.False(cs1.RunInTransaction);
        Assert.Equal(RunOrder.Last, cs1.RunOrder);
        Assert.Equal("custom.sql", cs1.LogicalFilePath);
        Assert.Equal("Initial schema", cs1.Comment);
        Assert.Equal(["9:1234567890abcdef"], cs1.ValidCheckSums);

        Assert.NotNull(cs1.Preconditions);
        Assert.Equal(PreconditionOnFail.MarkRan, cs1.Preconditions!.OnFail);
        Assert.Equal(PreconditionOnError.Warn, cs1.Preconditions.OnError);
        Assert.Equal(PreconditionOnSqlOutput.Test, cs1.Preconditions.OnSqlOutput);
        Assert.Equal(2, cs1.Preconditions.Preconditions.Count);
        var sqlCheck = Assert.IsType<SqlCheckPrecondition>(cs1.Preconditions.Preconditions[0]);
        Assert.Equal("0", sqlCheck.ExpectedResult);
        Assert.Equal("SELECT COUNT(*) FROM sqlite_master WHERE name='users'", sqlCheck.Sql);
        var tableExists = Assert.IsType<TableExistsPrecondition>(cs1.Preconditions.Preconditions[1]);
        Assert.Equal("audit", tableExists.TableName);

        var sqlChange = Assert.IsType<SqlChange>(Assert.Single(cs1.Changes));
        Assert.Equal("CREATE TABLE users (id INTEGER PRIMARY KEY);", sqlChange.Sql);
        Assert.False(sqlChange.SplitStatements);
        Assert.True(sqlChange.StripComments);
        Assert.Equal("GO", sqlChange.EndDelimiter);
        Assert.Equal("DROP TABLE users;", cs1.Rollbacks[0].RawSql);

        var cs2 = log.ChangeSets[1];
        var rbFile = Assert.IsType<SqlFileChange>(Assert.Single(cs2.Rollbacks[0].Changes));
        Assert.Equal("undo/002.sql", rbFile.Path);
        Assert.True(rbFile.RelativeToChangelogFile);

        var cs3 = log.ChangeSets[2];
        Assert.True(cs3.Rollbacks[0].IsExplicitEmpty);
    }

    [Fact]
    public void RoundTrip_SerializeAndParse_PreservesSqlChangeSets()
    {
        var original = new DatabaseChangeLog
        {
            LogicalFilePath = "db/main.sql",
            ChangeSets =
            [
                new ChangeSet
                {
                    Id = "1",
                    Author = "dev",
                    Context = "prod",
                    Labels = "v2",
                    Comment = "Create table",
                    RunOnChange = true,
                    ValidCheckSums = ["ANY"],
                    Preconditions = new PreconditionSet
                    {
                        OnFail = PreconditionOnFail.MarkRan,
                        Preconditions =
                        [
                            new SqlCheckPrecondition { ExpectedResult = "0", Sql = "SELECT 0" }
                        ]
                    },
                    Changes =
                    [
                        new SqlChange { Sql = "CREATE TABLE a (id INT);", SplitStatements = false, EndDelimiter = "//" }
                    ],
                    Rollbacks =
                    [
                        new RollbackDefinition { RawSql = "DROP TABLE a;" }
                    ]
                }
            ]
        };

        var text = _serializer.Serialize(original);
        var reparsed = _parser.Parse("db/main.sql", text);

        Assert.Equal("db/main.sql", reparsed.LogicalFilePath);
        var cs = Assert.Single(reparsed.ChangeSets);
        Assert.Equal("1", cs.Id);
        Assert.Equal("dev", cs.Author);
        Assert.Equal("prod", cs.Context);
        Assert.Equal("v2", cs.Labels);
        Assert.Equal("Create table", cs.Comment);
        Assert.True(cs.RunOnChange);
        Assert.Equal(["ANY"], cs.ValidCheckSums);
        var sql = Assert.IsType<SqlChange>(Assert.Single(cs.Changes));
        Assert.Equal("CREATE TABLE a (id INT);", sql.Sql);
        Assert.False(sql.SplitStatements);
        Assert.Equal("//", sql.EndDelimiter);
        Assert.Equal("DROP TABLE a;", cs.Rollbacks[0].RawSql);
    }

    [Fact]
    public void Parse_MissingHeader_ThrowsChangeLogParseException()
    {
        Assert.Throws<ChangeLogParseException>(() => _parser.Parse("bad.sql", "SELECT 1;"));
    }

    [Fact]
    public void Parse_MalformedChangeSetId_ThrowsChangeLogParseException()
    {
        const string sql = """
            --liquibase formatted sql
            --changeset missingColon
            SELECT 1;
            """;
        Assert.Throws<ChangeLogParseException>(() => _parser.Parse("bad.sql", sql));
    }
}
