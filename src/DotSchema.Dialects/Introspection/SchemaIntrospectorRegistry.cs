using DotSchema.Core.Abstractions;
using DotSchema.Core.Exceptions;

namespace DotSchema.Dialects.Introspection;

public sealed class SchemaIntrospectorRegistry : ISchemaIntrospectorRegistry
{
    private readonly Dictionary<string, ISchemaIntrospector> _introspectors = new(StringComparer.OrdinalIgnoreCase);

    public SchemaIntrospectorRegistry()
    {
        Register(new SqliteSchemaIntrospector(), "sqlite", "sqlite3");
        Register(new PostgresSchemaIntrospector("postgresql"), "postgresql", "postgres", "pg", "pgsql");
        Register(new PostgresSchemaIntrospector("cockroachdb"), "cockroachdb", "cockroach", "crdb");
        Register(new AnsiInformationSchemaIntrospector("mysql"), "mysql", "mysql8");
        Register(new AnsiInformationSchemaIntrospector("mariadb"), "mariadb", "maria");
        Register(new AnsiInformationSchemaIntrospector("mssql"), "mssql", "sqlserver", "sql_server", "tsql");
        Register(new AnsiInformationSchemaIntrospector("h2"), "h2");
        Register(new AnsiInformationSchemaIntrospector("hsqldb"), "hsqldb", "hsql");
        Register(new AnsiInformationSchemaIntrospector("derby"), "derby", "apache_derby");
        Register(new AnsiInformationSchemaIntrospector("db2"), "db2", "db2i", "db2z");
        Register(new AnsiInformationSchemaIntrospector("sybase"), "sybase", "asa", "ase");
        Register(new AnsiInformationSchemaIntrospector("snowflake"), "snowflake");
        Register(new AnsiInformationSchemaIntrospector("duckdb"), "duckdb");
        Register(new AnsiInformationSchemaIntrospector("oracle"), "oracle", "orcl");
        Register(new AnsiInformationSchemaIntrospector("informix"), "informix");
        Register(new AnsiInformationSchemaIntrospector("firebird"), "firebird", "fb");
    }

    private void Register(ISchemaIntrospector introspector, params string[] names)
    {
        foreach (var name in names)
        {
            _introspectors[name] = introspector;
        }
    }

    public ISchemaIntrospector GetByDialect(string dialectName)
    {
        if (TryGetByDialect(dialectName, out var introspector) && introspector is not null)
        {
            return introspector;
        }

        throw new ConfigurationException($"No schema introspector is registered for dialect '{dialectName}'.");
    }

    public bool TryGetByDialect(string dialectName, out ISchemaIntrospector? introspector)
    {
        if (string.IsNullOrWhiteSpace(dialectName))
        {
            introspector = null;
            return false;
        }

        return _introspectors.TryGetValue(dialectName.Trim(), out introspector);
    }
}
