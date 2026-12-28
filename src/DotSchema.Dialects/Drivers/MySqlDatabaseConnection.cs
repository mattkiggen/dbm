using System.Data.Common;
using DotSchema.Core.Abstractions;
using DotSchema.Dialects.Urls;
using MySqlConnector;

namespace DotSchema.Dialects.Drivers;

public sealed class MySqlDatabaseConnection(string connectionString, string dialectName = "mysql")
    : AdoNetDatabaseConnectionBase(connectionString)
{
    public override string DialectName => dialectName;
    public override string? DatabaseProductName => dialectName == "mariadb" ? "MariaDB" : "MySQL";

    protected override DbConnection CreateDbConnection(string connectionString) =>
        new MySqlConnection(connectionString);
}

public sealed class MySqlDatabaseDriver(string dialectName = "mysql") : IDatabaseDriver
{
    public string DialectName => dialectName;

    public bool CanHandle(string connectionString)
    {
        try
        {
            var parsed = JdbcUrlParser.Parse(connectionString);
            return !parsed.IsOffline && parsed.DialectName == dialectName;
        }
        catch
        {
            return false;
        }
    }

    public IDatabaseConnection CreateConnection(string connectionString)
    {
        var parsed = JdbcUrlParser.Parse(connectionString);
        return new MySqlDatabaseConnection(parsed.ConnectionString, dialectName);
    }
}
