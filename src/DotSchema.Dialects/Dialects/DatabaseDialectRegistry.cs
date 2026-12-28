using DotSchema.Core.Abstractions;
using DotSchema.Core.Exceptions;
using DotSchema.Dialects.Urls;

namespace DotSchema.Dialects.Dialects;

/// <summary>
/// Registry of all 16 supported Liquibase SQL dialects and their aliases.
/// </summary>
public sealed class DatabaseDialectRegistry : IDatabaseDialectRegistry
{
    private readonly Dictionary<string, IDatabaseDialect> _byName = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<string> _supportedDialects = [];

    public DatabaseDialectRegistry()
    {
        Register(new SqliteDialect());
        Register(new PostgresDialect());
        Register(new MySqlDialect());
        Register(new MariaDbDialect());
        Register(new MsSqlDialect());
        Register(new OracleDialect());
        Register(new H2Dialect());
        Register(new HsqlDbDialect());
        Register(new DerbyDialect());
        Register(new CockroachDbDialect());
        Register(new Db2Dialect());
        Register(new InformixDialect());
        Register(new FirebirdDialect());
        Register(new SybaseDialect());
        Register(new SnowflakeDialect());
        Register(new DuckDbDialect());
    }

    public IReadOnlyList<string> SupportedDialects => _supportedDialects;

    private void Register(IDatabaseDialect dialect)
    {
        _supportedDialects.Add(dialect.Name);
        _byName[dialect.Name] = dialect;
        foreach (var alias in dialect.Aliases)
        {
            _byName[alias] = dialect;
        }
    }

    public IDatabaseDialect GetByName(string name)
    {
        if (TryGetByName(name, out var dialect) && dialect is not null)
        {
            return dialect;
        }

        throw new ConfigurationException(
            $"Unsupported database dialect '{name}'. Supported dialects: {string.Join(", ", _supportedDialects)}.");
    }

    public bool TryGetByName(string name, out IDatabaseDialect? dialect)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            dialect = null;
            return false;
        }

        return _byName.TryGetValue(name.Trim(), out dialect);
    }

    public IDatabaseDialect DetectFromConnectionString(string connectionString)
    {
        var parsed = JdbcUrlParser.Parse(connectionString);
        return GetByName(parsed.DialectName);
    }
}
