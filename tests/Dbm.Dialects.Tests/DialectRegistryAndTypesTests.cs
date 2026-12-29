using Dbm.Core.Abstractions;
using Dbm.Core.Exceptions;
using Dbm.Core.Model;
using Xunit;

namespace Dbm.Dialects.Tests;

public sealed class DialectRegistryAndTypesTests
{
    private readonly DialectServices _services = DbmDialectsFactory.Create();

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
    [InlineData("postgresql", "my_schema", "SET search_path TO my_schema, public")]
    [InlineData("cockroachdb", "my_schema", "SET search_path TO my_schema, public")]
    [InlineData("mysql", "my_db", "USE my_db")]
    [InlineData("mariadb", "my_db", "USE my_db")]
    [InlineData("oracle", "MY_SCHEMA", "ALTER SESSION SET CURRENT_SCHEMA = MY_SCHEMA")]
    [InlineData("h2", "APP", "SET SCHEMA APP")]
    [InlineData("hsqldb", "APP", "SET SCHEMA APP")]
    [InlineData("derby", "APP", "SET SCHEMA APP")]
    [InlineData("db2", "APP", "SET SCHEMA APP")]
    [InlineData("snowflake", "APP", "USE SCHEMA APP")]
    [InlineData("sqlite", "main", null)]
    public void GenerateSetDefaultSchemaSql_MatchesDialect(string dialectName, string schema, string? expected)
    {
        var dialect = _services.DialectRegistry.GetByName(dialectName);
        Assert.Equal(expected, dialect.GenerateSetDefaultSchemaSql(schema));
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

    [Fact]
    public void SavepointsAndBatchInsertCapabilities_MatchDialectSemantics()
    {
        var sqlite = _services.DialectRegistry.GetByName("sqlite");
        var pg = _services.DialectRegistry.GetByName("postgresql");
        var mysql = _services.DialectRegistry.GetByName("mysql");
        var mssql = _services.DialectRegistry.GetByName("mssql");
        var oracle = _services.DialectRegistry.GetByName("oracle");
        var duckdb = _services.DialectRegistry.GetByName("duckdb");
        var snowflake = _services.DialectRegistry.GetByName("snowflake");

        foreach (var name in new[] { "sqlite", "postgresql", "cockroachdb", "mysql", "mariadb", "mssql", "h2", "oracle", "hsqldb", "firebird", "db2", "duckdb" })
        {
            Assert.True(_services.DialectRegistry.GetByName(name).SupportsSavepoints, $"{name} should support savepoints");
        }

        Assert.Equal("SAVEPOINT sp_1", sqlite.GenerateSavepointSql("sp_1"));
        Assert.Equal("RELEASE SAVEPOINT sp_1", sqlite.GenerateReleaseSavepointSql("sp_1"));
        Assert.Equal("ROLLBACK TO SAVEPOINT sp_1", sqlite.GenerateRollbackToSavepointSql("sp_1"));

        Assert.Equal("SAVE TRANSACTION sp_1", mssql.GenerateSavepointSql("sp_1"));
        Assert.Equal(string.Empty, mssql.GenerateReleaseSavepointSql("sp_1"));
        Assert.Equal("ROLLBACK TRANSACTION sp_1", mssql.GenerateRollbackToSavepointSql("sp_1"));

        Assert.Equal("SAVEPOINT sp_1", oracle.GenerateSavepointSql("sp_1"));
        Assert.Equal(string.Empty, oracle.GenerateReleaseSavepointSql("sp_1"));
        Assert.Equal("ROLLBACK TO SAVEPOINT sp_1", oracle.GenerateRollbackToSavepointSql("sp_1"));

        foreach (var name in new[] { "sqlite", "postgresql", "mysql", "mariadb", "mssql", "cockroachdb", "duckdb", "snowflake", "h2" })
        {
            Assert.Equal(250, _services.DialectRegistry.GetByName(name).MaxBatchInsertRows);
        }

        Assert.True(sqlite.SupportsNativeUpsert);
        Assert.True(pg.SupportsNativeUpsert);
        Assert.True(mysql.SupportsNativeUpsert);
        Assert.True(duckdb.SupportsNativeUpsert);
        Assert.False(snowflake.SupportsNativeUpsert);
    }

    [Fact]
    public void GenerateUpsertSql_ProducesNativeDialectSql()
    {
        var sqlite = _services.DialectRegistry.GetByName("sqlite");
        var pg = _services.DialectRegistry.GetByName("postgresql");
        var mysql = _services.DialectRegistry.GetByName("mysql");

        var sqliteUpdate = sqlite.GenerateUpsertSql("users", ["id", "name", "email"], ["id"], ["name", "email"], ["@p0", "@p1", "@p2"]);
        Assert.Equal("INSERT INTO users (id, name, email) VALUES (@p0, @p1, @p2) ON CONFLICT (id) DO UPDATE SET name = EXCLUDED.name, email = EXCLUDED.email", sqliteUpdate);

        var sqliteNoOp = sqlite.GenerateUpsertSql("users", ["id"], ["id"], [], ["@p0"]);
        Assert.Equal("INSERT INTO users (id) VALUES (@p0) ON CONFLICT (id) DO NOTHING", sqliteNoOp);

        var pgUpdate = pg.GenerateUpsertSql("public.users", ["id", "name"], ["id"], ["name"], ["@p0", "@p1"]);
        Assert.Equal("INSERT INTO public.users (id, name) VALUES (@p0, @p1) ON CONFLICT (id) DO UPDATE SET name = EXCLUDED.name", pgUpdate);

        var mysqlUpdate = mysql.GenerateUpsertSql("users", ["`id`", "`name`"], ["`id`"], ["`name`"], ["@p0", "@p1"]);
        Assert.Equal("INSERT INTO users (`id`, `name`) VALUES (@p0, @p1) ON DUPLICATE KEY UPDATE `name` = VALUES(`name`)", mysqlUpdate);

        var mysqlNoOp = mysql.GenerateUpsertSql("users", ["`id`"], ["`id`"], [], ["@p0"]);
        Assert.Equal("INSERT IGNORE INTO users (`id`) VALUES (@p0)", mysqlNoOp);
    }
}
