using System.Data.Common;
using DotSchema.Core.Abstractions;
using DotSchema.Dialects.Urls;
using Microsoft.Data.Sqlite;

namespace DotSchema.Dialects.Drivers;

public sealed class SqliteDatabaseConnection(string connectionString)
    : AdoNetDatabaseConnectionBase(connectionString)
{
    public override string DialectName => "sqlite";
    public override string? DatabaseProductName => "SQLite";

    protected override DbConnection CreateDbConnection(string connectionString) =>
        new SqliteConnection(connectionString);

    protected override void OnOpened(DbConnection connection)
    {
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "PRAGMA foreign_keys = ON;";
        cmd.ExecuteNonQuery();
    }
}

public sealed class SqliteDatabaseDriver : IDatabaseDriver
{
    public string DialectName => "sqlite";

    public bool CanHandle(string connectionString)
    {
        try
        {
            var parsed = JdbcUrlParser.Parse(connectionString);
            return !parsed.IsOffline && parsed.DialectName == "sqlite";
        }
        catch
        {
            return false;
        }
    }

    public IDatabaseConnection CreateConnection(string connectionString)
    {
        var parsed = JdbcUrlParser.Parse(connectionString);
        return new SqliteDatabaseConnection(parsed.ConnectionString);
    }
}
