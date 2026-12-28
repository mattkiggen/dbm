using System.Data.Common;
using DotSchema.Core.Abstractions;
using DotSchema.Dialects.Urls;
using Npgsql;

namespace DotSchema.Dialects.Drivers;

public sealed class PostgresDatabaseConnection(string connectionString, string dialectName = "postgresql")
    : AdoNetDatabaseConnectionBase(connectionString)
{
    public override string DialectName => dialectName;
    public override string? DatabaseProductName => dialectName == "cockroachdb" ? "CockroachDB" : "PostgreSQL";

    protected override DbConnection CreateDbConnection(string connectionString) =>
        new NpgsqlConnection(connectionString);
}

public sealed class PostgresDatabaseDriver(string dialectName = "postgresql") : IDatabaseDriver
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
        return new PostgresDatabaseConnection(parsed.ConnectionString, dialectName);
    }
}
