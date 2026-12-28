using DotSchema.Core.Abstractions;
using DotSchema.Core.Exceptions;
using DotSchema.Core.Model;
using Xunit;

namespace DotSchema.Dialects.Tests;

public sealed class DialectRegistryAndTypesTests
{
    private readonly DialectServices _services = DotSchemaDialectsFactory.Create();

    [Fact]
    public void Registry_ContainsAll16LiquibaseDialects()
    {
        var expected = new[]
        {
            "sqlite", "postgresql", "mysql", "mariadb", "mssql", "oracle",
            "h2", "hsqldb", "derby", "cockroachdb", "db2", "informix",
            "firebird", "sybase", "snowflake", "duckdb"
        };

        Assert.Equal(16, _services.DialectRegistry.SupportedDialects.Count);
        foreach (var name in expected)
        {
            Assert.True(_services.DialectRegistry.TryGetByName(name, out var dialect), $"Missing dialect '{name}'");
            Assert.NotNull(dialect);
            Assert.Equal(name, dialect.Name);
        }
    }

    [Theory]
    [InlineData("postgres", "postgresql")]
    [InlineData("pg", "postgresql")]
    [InlineData("pgsql", "postgresql")]
    [InlineData("sqlserver", "mssql")]
    [InlineData("sql_server", "mssql")]
    [InlineData("tsql", "mssql")]
    [InlineData("sqlite3", "sqlite")]
    [InlineData("mysql8", "mysql")]
    [InlineData("maria", "mariadb")]
    [InlineData("orcl", "oracle")]
    [InlineData("hsql", "hsqldb")]
    [InlineData("apache_derby", "derby")]
    [InlineData("cockroach", "cockroachdb")]
    [InlineData("crdb", "cockroachdb")]
    [InlineData("db2i", "db2")]
    [InlineData("fb", "firebird")]
    [InlineData("asa", "sybase")]
    [InlineData("ase", "sybase")]
    public void Registry_ResolvesAliases(string alias, string canonicalName)
    {
        var dialect = _services.DialectRegistry.GetByName(alias);
        Assert.Equal(canonicalName, dialect.Name);
    }

    [Fact]
    public void Registry_ThrowsForUnknownDialect()
    {
        Assert.Throws<ConfigurationException>(() => _services.DialectRegistry.GetByName("unknown_db"));
    }

    [Theory]
    [InlineData("postgresql", "users", ObjectQuotingStrategy.Legacy, "users")]
    [InlineData("postgresql", "users", ObjectQuotingStrategy.QuoteAllObjects, "\"users\"")]
    [InlineData("postgresql", "order", ObjectQuotingStrategy.QuoteOnlyReservedWords, "\"order\"")]
    [InlineData("postgresql", "users", ObjectQuotingStrategy.QuoteOnlyReservedWords, "users")]
    [InlineData("mysql", "users", ObjectQuotingStrategy.QuoteAllObjects, "`users`")]
    [InlineData("mysql", "select", ObjectQuotingStrategy.QuoteOnlyReservedWords, "`select`")]
    [InlineData("mariadb", "my table", ObjectQuotingStrategy.Legacy, "`my table`")]
    [InlineData("mssql", "users", ObjectQuotingStrategy.QuoteAllObjects, "[users]")]
    [InlineData("mssql", "user", ObjectQuotingStrategy.QuoteOnlyReservedWords, "[user]")]
    [InlineData("oracle", "users", ObjectQuotingStrategy.QuoteAllObjects, "\"users\"")]
    [InlineData("sqlite", "my-table", ObjectQuotingStrategy.Legacy, "\"my-table\"")]
    public void QuotingStrategies_BehavePerDialect(string dialectName, string identifier, ObjectQuotingStrategy strategy, string expected)
    {
        var dialect = _services.DialectRegistry.GetByName(dialectName);
        Assert.Equal(expected, dialect.QuoteIdentifier(identifier, strategy));
    }

    [Theory]
    [InlineData("sqlite", "BOOLEAN", "INTEGER")]
    [InlineData("sqlite", "BIGINT", "INTEGER")]
    [InlineData("sqlite", "BLOB", "BLOB")]
    [InlineData("sqlite", "TIMESTAMPTZ", "TEXT")]
    [InlineData("postgresql", "BOOLEAN", "BOOLEAN")]
    [InlineData("postgresql", "BLOB", "BYTEA")]
    [InlineData("postgresql", "TIMESTAMPTZ", "TIMESTAMPTZ")]
    [InlineData("postgresql", "CLOB", "TEXT")]
    [InlineData("postgresql", "UUID", "UUID")]
    [InlineData("postgresql", "JSONB", "JSONB")]
    [InlineData("mysql", "BOOLEAN", "TINYINT(1)")]
    [InlineData("mysql", "CLOB", "LONGTEXT")]
    [InlineData("mysql", "BLOB", "LONGBLOB")]
    [InlineData("mysql", "UUID", "CHAR(36)")]
    [InlineData("mysql", "JSON", "JSON")]
    [InlineData("mssql", "VARCHAR(100)", "VARCHAR(100)")]
    [InlineData("mssql", "NVARCHAR(100)", "NVARCHAR(100)")]
    [InlineData("mssql", "BOOLEAN", "BIT")]
    [InlineData("mssql", "TIMESTAMP", "DATETIME2")]
    [InlineData("mssql", "TIMESTAMPTZ", "DATETIMEOFFSET")]
    [InlineData("mssql", "BLOB", "VARBINARY(MAX)")]
    [InlineData("mssql", "UUID", "UNIQUEIDENTIFIER")]
    [InlineData("oracle", "VARCHAR(100)", "VARCHAR2(100)")]
    [InlineData("oracle", "DECIMAL(10, 2)", "NUMBER(10, 2)")]
    [InlineData("oracle", "CLOB", "CLOB")]
    [InlineData("oracle", "BLOB", "BLOB")]
    [InlineData("oracle", "BOOLEAN", "NUMBER(1)")]
    [InlineData("oracle", "UUID", "RAW(16)")]
    [InlineData("cockroachdb", "INT", "INT8")]
    [InlineData("snowflake", "JSON", "VARIANT")]
    [InlineData("duckdb", "TIMESTAMPTZ", "TIMESTAMPTZ")]
    [InlineData("firebird", "TEXT", "BLOB SUB_TYPE TEXT")]
    [InlineData("db2", "BOOLEAN", "SMALLINT")]
    public void MapDataType_MapsCorrectly(string dialectName, string genericType, string expected)
    {
        var dialect = _services.DialectRegistry.GetByName(dialectName);
        Assert.Equal(expected, dialect.MapDataType(genericType));
    }

    [Theory]
    [InlineData("sqlite")]
    [InlineData("postgresql")]
    [InlineData("mysql")]
    [InlineData("mariadb")]
    [InlineData("mssql")]
    [InlineData("oracle")]
    [InlineData("h2")]
    [InlineData("hsqldb")]
    [InlineData("derby")]
    [InlineData("cockroachdb")]
    [InlineData("db2")]
    [InlineData("informix")]
    [InlineData("firebird")]
    [InlineData("sybase")]
    [InlineData("snowflake")]
    [InlineData("duckdb")]
    public void TrackingTables_HaveExactLiquibaseColumns(string dialectName)
    {
        var dialect = _services.DialectRegistry.GetByName(dialectName);
        var clSql = dialect.GenerateCreateChangeLogTableSql("DATABASECHANGELOG", null);
        Assert.Single(clSql);
        var sql = clSql[0].Sql;
        foreach (var col in new[]
                 {
                     "ID", "AUTHOR", "FILENAME", "DATEEXECUTED", "ORDEREXECUTED", "EXECTYPE",
                     "MD5SUM", "DESCRIPTION", "COMMENTS", "TAG", "LIQUIBASE", "CONTEXTS",
                     "LABELS", "DEPLOYMENT_ID"
                 })
        {
            Assert.Contains(col, sql, StringComparison.OrdinalIgnoreCase);
        }

        var lockSql = dialect.GenerateCreateChangeLogLockTableSql("DATABASECHANGELOGLOCK", null);
        Assert.Single(lockSql);
        foreach (var col in new[] { "ID", "LOCKED", "LOCKGRANTED", "LOCKEDBY" })
        {
            Assert.Contains(col, lockSql[0].Sql, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public void FormatTableName_RespectsSchemaSupport()
    {
        var sqlite = _services.DialectRegistry.GetByName("sqlite");
        var pg = _services.DialectRegistry.GetByName("postgresql");
        var mssql = _services.DialectRegistry.GetByName("mssql");

        Assert.Equal("users", sqlite.FormatTableName("cat", "public", "users"));
        Assert.Equal("public.users", pg.FormatTableName(null, "public", "users"));
        Assert.Equal("mydb.public.users", pg.FormatTableName("mydb", "public", "users"));
        Assert.Equal("[dbo].[users]", mssql.FormatTableName(null, "dbo", "users", ObjectQuotingStrategy.QuoteAllObjects));
    }

    [Fact]
    public void IntrospectorRegistry_CoversAll16Dialects()
    {
        foreach (var name in _services.DialectRegistry.SupportedDialects)
        {
            Assert.True(_services.IntrospectorRegistry.TryGetByDialect(name, out var introspector));
            Assert.NotNull(introspector);
        }
    }
}
