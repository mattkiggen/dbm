using System.Collections.Frozen;
using DotSchema.Core.Abstractions;
using DotSchema.Core.Exceptions;
using DotSchema.Dialects.Urls;

namespace DotSchema.Dialects.Dialects;

/// <summary>
/// Registry of all 16 supported Liquibase SQL dialects and their aliases.
/// </summary>
public sealed class DatabaseDialectRegistry : IDatabaseDialectRegistry
{
    private readonly FrozenDictionary<string, IDatabaseDialect> _byName;
    private readonly string[] _supportedDialects;

    public DatabaseDialectRegistry()
    {
        IDatabaseDialect[] dialects =
        [
            new SqliteDialect(),
            new PostgresDialect(),
            new MySqlDialect(),
            new MariaDbDialect(),
            new MsSqlDialect(),
            new OracleDialect(),
            new H2Dialect(),
            new HsqlDbDialect(),
            new DerbyDialect(),
            new CockroachDbDialect(),
            new Db2Dialect(),
            new InformixDialect(),
            new FirebirdDialect(),
            new SybaseDialect(),
            new SnowflakeDialect(),
            new DuckDbDialect()
        ];

        var byName = new Dictionary<string, IDatabaseDialect>(dialects.Length * 3, StringComparer.OrdinalIgnoreCase);
        _supportedDialects = new string[dialects.Length];
        for (var i = 0; i < dialects.Length; i++)
        {
            var dialect = dialects[i];
            _supportedDialects[i] = dialect.Name;
            byName[dialect.Name] = dialect;
            foreach (var alias in dialect.Aliases)
            {
                byName[alias] = dialect;
            }
        }

        _byName = byName.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);
    }

    public IReadOnlyList<string> SupportedDialects => _supportedDialects;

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
