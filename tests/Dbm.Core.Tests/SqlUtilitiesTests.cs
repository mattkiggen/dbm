using Dbm.Core.Model;
using Dbm.Core.Sql;
using Xunit;

namespace Dbm.Core.Tests;

public sealed class SqlUtilitiesTests
{
    [Fact]
    public void SqlSplitter_SplitsRespectingQuotesEscapesAndComments()
    {
        var sql = """
            -- Leading comment with ; semicolon
            INSERT INTO users (name, bio) VALUES ('O''Brien; Jr.', 'hello; world');
            /* Multi-line comment
               /* nested comment with ; */
               still comment ; */
            INSERT INTO "weird;table" (`col;1`) VALUES ('done');
            """;

        var kept = SqlSplitter.Split(sql, splitStatements: true, stripComments: false);
        Assert.Equal(2, kept.Count);
        Assert.Contains("O''Brien; Jr.", kept[0]);
        Assert.Contains("-- Leading comment", kept[0]);
        Assert.Contains("/* Multi-line comment", kept[1]);

        var stripped = SqlSplitter.Split(sql, splitStatements: true, stripComments: true);
        Assert.Equal(2, stripped.Count);
        Assert.DoesNotContain("-- Leading comment", stripped[0]);
        Assert.StartsWith("INSERT INTO users", stripped[0]);
        Assert.DoesNotContain("Multi-line comment", stripped[1]);
        Assert.StartsWith("INSERT INTO \"weird;table\"", stripped[1]);
    }

    [Fact]
    public void SqlSplitter_HandlesPostgresDollarQuoting()
    {
        var sql = """
            CREATE FUNCTION add_one(x INT) RETURNS INT AS $$
            BEGIN
                RETURN x + 1;
            END;
            $$ LANGUAGE plpgsql;

            CREATE FUNCTION greet() RETURNS TEXT AS $body$
            BEGIN
                RETURN 'hi; there';
            END;
            $body$ LANGUAGE plpgsql;
            """;

        var statements = SqlSplitter.Split(sql);
        Assert.Equal(2, statements.Count);
        Assert.Contains("RETURN x + 1;", statements[0]);
        Assert.Contains("RETURN 'hi; there';", statements[1]);
    }

    [Fact]
    public void SqlSplitter_HandlesPostgresEscapeStrings()
    {
        var sql = """
            INSERT INTO notes (body) VALUES (E'don\'t; split');
            INSERT INTO notes (body) VALUES (e'escaped \\');
            INSERT INTO notes (body) VALUES (E'two \\\' escaped; chars');
            SELECT 'not_escape' || E'still; ok';
            """;

        var statements = SqlSplitter.Split(sql);
        Assert.Equal(4, statements.Count);
        Assert.Contains("E'don\\'t; split'", statements[0]);
        Assert.Contains("e'escaped \\\\'", statements[1]);
        Assert.Contains("E'two \\\\\\' escaped; chars'", statements[2]);
        Assert.Contains("E'still; ok'", statements[3]);

        // Identifier ending in 'E'/'e' right before a normal string literal should NOT enable backslash escaping.
        var nonEscape = SqlSplitter.Split("SELECT NAME'a\\' ; SELECT 2;");
        Assert.Equal(2, nonEscape.Count);
    }

    [Fact]
    public void SqlSplitter_HandlesSqlServerGoAndOracleSlash()
    {
        var tsql = """
            CREATE TABLE t1 (id INT)
            GO
            INSERT INTO t1 VALUES (1)
            -- GO inside comment should not split
            INSERT INTO t1 VALUES (2)
            go
            SELECT '
            GO
            ' AS txt
            """;

        var tsqlStmts = SqlSplitter.Split(tsql, splitStatements: true, stripComments: false, endDelimiter: "GO");
        Assert.Equal(3, tsqlStmts.Count);
        Assert.Equal("CREATE TABLE t1 (id INT)", tsqlStmts[0]);
        Assert.Contains("INSERT INTO t1 VALUES (2)", tsqlStmts[1]);
        Assert.Contains("GO", tsqlStmts[2]);

        var oracleSql = """
            CREATE OR REPLACE PROCEDURE p1 IS
            BEGIN
              NULL;
            END;
            /
            CREATE OR REPLACE PROCEDURE p2 IS
            BEGIN
              NULL;
            END;
            /
            """;

        var oracleStmts = SqlSplitter.Split(oracleSql, splitStatements: true, stripComments: false, endDelimiter: "/");
        Assert.Equal(2, oracleStmts.Count);
        Assert.Contains("PROCEDURE p1", oracleStmts[0]);
        Assert.Contains("PROCEDURE p2", oracleStmts[1]);
    }

    [Fact]
    public void SqlSplitter_HandlesCustomEndDelimiterAndNoSplitMode()
    {
        var sql = "SELECT 1; SELECT 2 // SELECT 3 //";
        var custom = SqlSplitter.Split(sql, splitStatements: true, stripComments: false, endDelimiter: "//");
        Assert.Equal(2, custom.Count);
        Assert.Equal("SELECT 1; SELECT 2", custom[0]);
        Assert.Equal("SELECT 3", custom[1]);

        var noSplit = SqlSplitter.Split("-- comment\nSELECT 1; SELECT 2;", splitStatements: false, stripComments: true);
        Assert.Single(noSplit);
        Assert.Equal("SELECT 1; SELECT 2;", noSplit[0]);
    }

    [Fact]
    public void ModifySqlApplier_AppliesAllModesAndFilters()
    {
        var rules = new List<ModifySqlRule>
        {
            new() { Mode = ModifySqlMode.Prepend, Value = "/* hdr */ " },
            new() { Mode = ModifySqlMode.Append, Value = " ENGINE=InnoDB", Dbms = "mysql" },
            new() { Mode = ModifySqlMode.Append, Value = " WITHOUT ROWID", Dbms = "sqlite" },
            new() { Mode = ModifySqlMode.Replace, Replace = "VARCHAR", With = "TEXT", Context = "dev" },
            new() { Mode = ModifySqlMode.RegExpReplace, Replace = @"\s+", With = " ", ApplyToRollback = true }
        };

        var forwardSqliteDev = ModifySqlApplier.Apply(
            "CREATE  TABLE   t (name VARCHAR(50))",
            rules,
            targetDbms: "sqlite",
            runtimeContexts: ["dev"],
            isRollback: false);

        Assert.Equal("/* hdr */ CREATE TABLE t (name TEXT(50)) WITHOUT ROWID", forwardSqliteDev);

        // On rollback, only rules with ApplyToRollback = true execute
        var rollbackSql = ModifySqlApplier.Apply(
            "DROP   TABLE   t",
            rules,
            targetDbms: "sqlite",
            runtimeContexts: ["dev"],
            isRollback: true);

        Assert.Equal("DROP TABLE t", rollbackSql);
    }
}
