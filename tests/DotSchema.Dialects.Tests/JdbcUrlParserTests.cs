using DotSchema.Core.Exceptions;
using DotSchema.Dialects.Urls;
using Xunit;

namespace DotSchema.Dialects.Tests;

public sealed class JdbcUrlParserTests
{
    [Fact]
    public void Parse_JdbcSqlite_InMemoryAndFile()
    {
        var mem = JdbcUrlParser.Parse("jdbc:sqlite::memory:");
        Assert.Equal("sqlite", mem.DialectName);
        Assert.False(mem.IsOffline);
        Assert.Equal("Data Source=:memory:", mem.ConnectionString);

        var file = JdbcUrlParser.Parse("jdbc:sqlite:./app.db?cache=shared");
        Assert.Equal("sqlite", file.DialectName);
        Assert.Contains("Data Source=./app.db", file.ConnectionString);
        Assert.Contains("Cache=shared", file.ConnectionString);
    }

    [Fact]
    public void Parse_JdbcPostgres_TranslatesToNpgsql()
    {
        var parsed = JdbcUrlParser.Parse("jdbc:postgresql://db.example.com:5433/appdb?currentSchema=myschema&sslmode=Require&user=alice&password=secret");
        Assert.Equal("postgresql", parsed.DialectName);
        Assert.Contains("Host=db.example.com", parsed.ConnectionString);
        Assert.Contains("Port=5433", parsed.ConnectionString);
        Assert.Contains("Database=appdb", parsed.ConnectionString);
        Assert.Contains("Search Path=myschema", parsed.ConnectionString);
        Assert.Contains("SSL Mode=Require", parsed.ConnectionString);
        Assert.Contains("Username=alice", parsed.ConnectionString);
        Assert.Contains("Password=secret", parsed.ConnectionString);
    }

    [Fact]
    public void Parse_JdbcMySqlAndMariaDb_TranslatesToMySqlConnector()
    {
        var mysql = JdbcUrlParser.Parse("jdbc:mysql://localhost:3307/shop?useSSL=false&user=root");
        Assert.Equal("mysql", mysql.DialectName);
        Assert.Contains("Server=localhost;Port=3307;Database=shop", mysql.ConnectionString);
        Assert.Contains("SslMode=None", mysql.ConnectionString);
        Assert.Contains("User ID=root", mysql.ConnectionString);

        var maria = JdbcUrlParser.Parse("jdbc:mariadb://localhost/shop");
        Assert.Equal("mariadb", maria.DialectName);
        Assert.Contains("Port=3306", maria.ConnectionString);
    }

    [Fact]
    public void Parse_JdbcSqlServerAndOracle()
    {
        var mssql = JdbcUrlParser.Parse("jdbc:sqlserver://sql.local:1433;databaseName=mydb;encrypt=true;trustServerCertificate=true");
        Assert.Equal("mssql", mssql.DialectName);
        Assert.Contains("Server=sql.local,1433", mssql.ConnectionString);
        Assert.Contains("Database=mydb", mssql.ConnectionString);
        Assert.Contains("Encrypt=true", mssql.ConnectionString);
        Assert.Contains("TrustServerCertificate=true", mssql.ConnectionString);

        var oracle = JdbcUrlParser.Parse("jdbc:oracle:thin:scott/tiger@//ora.local:1521/ORCLPDB1");
        Assert.Equal("oracle", oracle.DialectName);
        Assert.Contains("Data Source=ora.local:1521/ORCLPDB1", oracle.ConnectionString);
        Assert.Contains("User Id=scott", oracle.ConnectionString);
        Assert.Contains("Password=tiger", oracle.ConnectionString);
    }

    [Fact]
    public void Parse_OfflineUrls_AllModes()
    {
        var parsed = JdbcUrlParser.Parse("offline:postgres?changeLogFile=/tmp/cl.csv&outputLiquibaseSql=all");
        Assert.True(parsed.IsOffline);
        Assert.Equal("postgresql", parsed.DialectName);
        Assert.Equal("/tmp/cl.csv", parsed.OfflineChangeLogFile);
        Assert.Equal("all", parsed.OfflineOutputLiquibaseSql);

        Assert.Throws<ConfigurationException>(() =>
            JdbcUrlParser.Parse("offline:mysql?outputLiquibaseSql=invalid"));
    }

    [Theory]
    [InlineData("Data Source=:memory:", "sqlite")]
    [InlineData("Data Source=/tmp/test.db", "sqlite")]
    [InlineData("Host=localhost;Port=5432;Database=app;Username=u;Password=p", "postgresql")]
    [InlineData("Server=localhost;Port=3306;Database=app;Uid=root;Pwd=secret", "mysql")]
    [InlineData("Server=localhost;Initial Catalog=app;Integrated Security=true", "mssql")]
    public void Parse_NativeConnectionStrings_DetectsDialect(string cs, string expectedDialect)
    {
        var parsed = JdbcUrlParser.Parse(cs);
        Assert.Equal(expectedDialect, parsed.DialectName);
        Assert.False(parsed.IsOffline);
    }

    [Fact]
    public void DriverRegistry_DetectsLiveAndOfflineDrivers()
    {
        var registry = DotSchemaDialectsFactory.Create().DriverRegistry;
        Assert.Equal("sqlite", registry.GetDriver("jdbc:sqlite::memory:").DialectName);
        Assert.Equal("postgresql", registry.GetDriver("jdbc:postgresql://localhost/db").DialectName);
        Assert.Equal("mysql", registry.GetDriver("jdbc:mysql://localhost/db").DialectName);
        Assert.Equal("mariadb", registry.GetDriver("jdbc:mariadb://localhost/db").DialectName);
        Assert.Equal("offline", registry.GetDriver("offline:oracle?changeLogFile=out.csv").DialectName);
    }
}
