using DotSchema.Core.Abstractions;
using DotSchema.Core.Exceptions;
using DotSchema.Dialects.Urls;

namespace DotSchema.Dialects.Drivers;

public sealed class DatabaseDriverRegistry : IDatabaseDriverRegistry
{
    private readonly OfflineDatabaseDriver _offlineDriver = new();
    private readonly Dictionary<string, IDatabaseDriver> _drivers = new(StringComparer.OrdinalIgnoreCase);

    public DatabaseDriverRegistry()
    {
        Register(new SqliteDatabaseDriver());
        Register(new PostgresDatabaseDriver("postgresql"));
        Register(new PostgresDatabaseDriver("cockroachdb"));
        Register(new MySqlDatabaseDriver("mysql"));
        Register(new MySqlDatabaseDriver("mariadb"));
    }

    private void Register(IDatabaseDriver driver)
    {
        _drivers[driver.DialectName] = driver;
    }

    public IDatabaseDriver GetDriver(string connectionString, string? explicitDialect = null)
    {
        if (TryGetDriver(connectionString, explicitDialect, out var driver) && driver is not null)
        {
            return driver;
        }

        throw new ConfigurationException(
            $"No live database driver is available for connection string '{connectionString}' (dialect '{explicitDialect ?? "auto"}'). " +
            "Supported live drivers: sqlite, postgresql, cockroachdb, mysql, mariadb, offline.");
    }

    public bool TryGetDriver(string connectionString, string? explicitDialect, out IDatabaseDriver? driver)
    {
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            driver = null;
            return false;
        }

        if (_offlineDriver.CanHandle(connectionString))
        {
            driver = _offlineDriver;
            return true;
        }

        if (!string.IsNullOrWhiteSpace(explicitDialect))
        {
            var normalized = explicitDialect.Trim().ToLowerInvariant() switch
            {
                "postgres" or "pg" or "pgsql" => "postgresql",
                "sqlite3" => "sqlite",
                "mysql8" => "mysql",
                "maria" => "mariadb",
                "cockroach" or "crdb" => "cockroachdb",
                _ => explicitDialect.Trim().ToLowerInvariant()
            };
            return _drivers.TryGetValue(normalized, out driver);
        }

        try
        {
            var parsed = JdbcUrlParser.Parse(connectionString);
            return _drivers.TryGetValue(parsed.DialectName, out driver);
        }
        catch
        {
            driver = null;
            return false;
        }
    }
}
