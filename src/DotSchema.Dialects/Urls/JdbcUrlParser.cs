using System.Text;
using DotSchema.Core.Exceptions;

namespace DotSchema.Dialects.Urls;

public sealed record ParsedConnectionInfo(
    string DialectName,
    string ConnectionString,
    bool IsOffline,
    string? OfflineChangeLogFile = null,
    string OfflineOutputLiquibaseSql = "data_only",
    IReadOnlyDictionary<string, string>? Options = null);

/// <summary>
/// Parses both Liquibase JDBC URLs (<c>jdbc:sqlite:...</c>, <c>jdbc:postgresql://...</c>,
/// <c>jdbc:mysql://...</c>, <c>jdbc:mariadb://...</c>, <c>jdbc:sqlserver://...</c>,
/// <c>jdbc:oracle:...</c>, <c>offline:&lt;dbms&gt;?...</c>, etc.) and native .NET connection strings.
/// </summary>
public static class JdbcUrlParser
{
    public static ParsedConnectionInfo Parse(string input)
    {
        if (string.IsNullOrWhiteSpace(input))
        {
            throw new ConfigurationException("Database URL / connection string cannot be empty.");
        }

        var trimmed = input.Trim();

        if (trimmed.StartsWith("offline:", StringComparison.OrdinalIgnoreCase))
        {
            return ParseOfflineUrl(trimmed);
        }

        if (trimmed.StartsWith("jdbc:", StringComparison.OrdinalIgnoreCase))
        {
            return ParseJdbcUrl(trimmed);
        }

        return ParseNativeConnectionString(trimmed);
    }

    private static ParsedConnectionInfo ParseOfflineUrl(string url)
    {
        var rest = url["offline:".Length..];
        string dbmsPart;
        string? queryPart = null;

        var qIdx = rest.IndexOf('?');
        if (qIdx >= 0)
        {
            dbmsPart = rest[..qIdx].Trim();
            queryPart = rest[(qIdx + 1)..];
        }
        else
        {
            dbmsPart = rest.Trim();
        }

        if (string.IsNullOrWhiteSpace(dbmsPart))
        {
            throw new ConfigurationException($"Invalid offline URL '{url}': missing database dialect name.");
        }

        var options = ParseQueryParameters(queryPart, '&');
        var dialect = NormalizeDialect(dbmsPart);
        var changeLogFile = GetOption(options, "changeLogFile") ?? "databasechangelog.csv";
        var outputSql = GetOption(options, "outputLiquibaseSql")?.ToLowerInvariant() ?? "data_only";
        if (outputSql is not ("all" or "data_only" or "none"))
        {
            throw new ConfigurationException($"Invalid outputLiquibaseSql value '{outputSql}' in offline URL '{url}'. Expected 'all', 'data_only', or 'none'.");
        }

        return new ParsedConnectionInfo(
            DialectName: dialect,
            ConnectionString: url,
            IsOffline: true,
            OfflineChangeLogFile: changeLogFile,
            OfflineOutputLiquibaseSql: outputSql,
            Options: options);
    }

    private static ParsedConnectionInfo ParseJdbcUrl(string url)
    {
        var body = url["jdbc:".Length..];
        var colonIdx = body.IndexOf(':');
        if (colonIdx <= 0)
        {
            throw new ConfigurationException($"Invalid JDBC URL '{url}'.");
        }

        var scheme = body[..colonIdx].ToLowerInvariant();
        var remainder = body[(colonIdx + 1)..];

        return scheme switch
        {
            "sqlite" => ParseJdbcSqlite(url, remainder),
            "postgresql" or "postgres" => ParseJdbcPostgres(url, remainder),
            "mysql" => ParseJdbcMySql(url, remainder, "mysql"),
            "mariadb" => ParseJdbcMySql(url, remainder, "mariadb"),
            "sqlserver" or "mssql" => ParseJdbcSqlServer(url, remainder),
            "oracle" => ParseJdbcOracle(url, remainder),
            "h2" => new ParsedConnectionInfo("h2", url, false),
            "hsqldb" => new ParsedConnectionInfo("hsqldb", url, false),
            "derby" => new ParsedConnectionInfo("derby", url, false),
            "cockroachdb" => ParseJdbcPostgres(url, remainder, "cockroachdb"),
            "db2" => new ParsedConnectionInfo("db2", url, false),
            "informix-sqli" or "informix" => new ParsedConnectionInfo("informix", url, false),
            "firebirdsql" or "firebird" => new ParsedConnectionInfo("firebird", url, false),
            "sybase" => new ParsedConnectionInfo("sybase", url, false),
            "snowflake" => new ParsedConnectionInfo("snowflake", url, false),
            "duckdb" => new ParsedConnectionInfo("duckdb", url, false),
            _ => throw new ConfigurationException($"Unsupported JDBC scheme '{scheme}' in URL '{url}'.")
        };
    }

    private static ParsedConnectionInfo ParseJdbcSqlite(string originalUrl, string remainder)
    {
        var pathAndQuery = remainder;
        string? query = null;
        var qIdx = pathAndQuery.IndexOf('?');
        if (qIdx >= 0)
        {
            query = pathAndQuery[(qIdx + 1)..];
            pathAndQuery = pathAndQuery[..qIdx];
        }

        var options = ParseQueryParameters(query, '&');
        var dataSource = pathAndQuery.Trim();
        if (string.IsNullOrEmpty(dataSource) || dataSource.Equals(":memory:", StringComparison.OrdinalIgnoreCase))
        {
            dataSource = ":memory:";
        }
        else if (dataSource.StartsWith("file:", StringComparison.OrdinalIgnoreCase))
        {
            dataSource = dataSource["file:".Length..];
        }

        var sb = new StringBuilder();
        sb.Append($"Data Source={dataSource}");
        foreach (var (k, v) in options)
        {
            if (k.Equals("mode", StringComparison.OrdinalIgnoreCase))
            {
                sb.Append($";Mode={v}");
            }
            else if (k.Equals("cache", StringComparison.OrdinalIgnoreCase))
            {
                sb.Append($";Cache={v}");
            }
            else if (k.Equals("password", StringComparison.OrdinalIgnoreCase))
            {
                sb.Append($";Password={v}");
            }
        }

        return new ParsedConnectionInfo("sqlite", sb.ToString(), false, Options: options);
    }

    private static ParsedConnectionInfo ParseJdbcPostgres(string originalUrl, string remainder, string dialectName = "postgresql")
    {
        var (host, port, database, query) = ParseHostPortDb(remainder, defaultPort: 5432);
        var options = ParseQueryParameters(query, '&');

        var sb = new StringBuilder();
        sb.Append($"Host={host};Port={port}");
        if (!string.IsNullOrEmpty(database))
        {
            sb.Append($";Database={database}");
        }

        AppendMappedOption(sb, options, "user", "Username");
        AppendMappedOption(sb, options, "username", "Username");
        AppendMappedOption(sb, options, "password", "Password");
        AppendMappedOption(sb, options, "currentSchema", "Search Path");
        AppendMappedOption(sb, options, "sslmode", "SSL Mode");
        AppendMappedOption(sb, options, "connectTimeout", "Timeout");
        AppendMappedOption(sb, options, "applicationName", "Application Name");

        return new ParsedConnectionInfo(dialectName, sb.ToString(), false, Options: options);
    }

    private static ParsedConnectionInfo ParseJdbcMySql(string originalUrl, string remainder, string dialectName)
    {
        var (host, port, database, query) = ParseHostPortDb(remainder, defaultPort: 3306);
        var options = ParseQueryParameters(query, '&');

        var sb = new StringBuilder();
        sb.Append($"Server={host};Port={port}");
        if (!string.IsNullOrEmpty(database))
        {
            sb.Append($";Database={database}");
        }

        AppendMappedOption(sb, options, "user", "User ID");
        AppendMappedOption(sb, options, "username", "User ID");
        AppendMappedOption(sb, options, "password", "Password");
        AppendMappedOption(sb, options, "useSSL", "SslMode", static v => v.Equals("false", StringComparison.OrdinalIgnoreCase) ? "None" : "Preferred");
        AppendMappedOption(sb, options, "sslMode", "SslMode");
        AppendMappedOption(sb, options, "connectTimeout", "Connection Timeout");

        return new ParsedConnectionInfo(dialectName, sb.ToString(), false, Options: options);
    }

    private static ParsedConnectionInfo ParseJdbcSqlServer(string originalUrl, string remainder)
    {
        var body = remainder.StartsWith("//", StringComparison.Ordinal) ? remainder[2..] : remainder;
        string hostPort;
        string? propsPart = null;
        var semiIdx = body.IndexOf(';');
        if (semiIdx >= 0)
        {
            hostPort = body[..semiIdx];
            propsPart = body[(semiIdx + 1)..];
        }
        else
        {
            hostPort = body;
        }

        var options = ParseQueryParameters(propsPart, ';');
        var server = hostPort.Replace(':', ',');
        var sb = new StringBuilder();
        sb.Append($"Server={server}");

        AppendMappedOption(sb, options, "databaseName", "Database");
        AppendMappedOption(sb, options, "database", "Database");
        AppendMappedOption(sb, options, "user", "User Id");
        AppendMappedOption(sb, options, "username", "User Id");
        AppendMappedOption(sb, options, "password", "Password");
        AppendMappedOption(sb, options, "encrypt", "Encrypt");
        AppendMappedOption(sb, options, "trustServerCertificate", "TrustServerCertificate");
        AppendMappedOption(sb, options, "integratedSecurity", "Integrated Security");

        return new ParsedConnectionInfo("mssql", sb.ToString(), false, Options: options);
    }

    private static ParsedConnectionInfo ParseJdbcOracle(string originalUrl, string remainder)
    {
        // Supports jdbc:oracle:thin:@host:port:SID, jdbc:oracle:thin:@//host:port/service, jdbc:oracle:thin:user/pass@host:port/service
        var options = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var atIdx = remainder.IndexOf('@');
        var target = atIdx >= 0 ? remainder[(atIdx + 1)..] : remainder;
        var sb = new StringBuilder($"Data Source={target.TrimStart('/')}");

        if (atIdx >= 0)
        {
            var beforeAt = remainder[..atIdx];
            var colonIdx = beforeAt.LastIndexOf(':');
            var creds = colonIdx >= 0 ? beforeAt[(colonIdx + 1)..] : beforeAt;
            var slashIdx = creds.IndexOf('/');
            if (slashIdx > 0)
            {
                var user = creds[..slashIdx];
                var pass = creds[(slashIdx + 1)..];
                if (!string.IsNullOrEmpty(user))
                {
                    options["user"] = user;
                    sb.Append($";User Id={user}");
                }

                if (!string.IsNullOrEmpty(pass))
                {
                    options["password"] = pass;
                    sb.Append($";Password={pass}");
                }
            }
        }

        return new ParsedConnectionInfo("oracle", sb.ToString(), false, Options: options);
    }

    private static ParsedConnectionInfo ParseNativeConnectionString(string cs)
    {
        var kv = ParseQueryParameters(cs, ';');
        var keys = kv.Keys.Select(k => k.ToLowerInvariant()).ToHashSet(StringComparer.Ordinal);

        // SQLite detection
        if (cs.Contains(":memory:", StringComparison.OrdinalIgnoreCase) ||
            (keys.Contains("data source") && !keys.Contains("host") && !keys.Contains("server") &&
             (cs.Contains(".db", StringComparison.OrdinalIgnoreCase) ||
              cs.Contains(".sqlite", StringComparison.OrdinalIgnoreCase) ||
              keys.Contains("cache") ||
              keys.Contains("mode") ||
              keys.Contains("foreign keys") ||
              !keys.Contains("initial catalog") && !keys.Contains("database") && !keys.Contains("user id"))))
        {
            return new ParsedConnectionInfo("sqlite", cs, false, Options: kv);
        }

        // PostgreSQL detection (Npgsql uses Host=)
        if (keys.Contains("host") || keys.Contains("search path") || keys.Contains("ssl mode"))
        {
            return new ParsedConnectionInfo("postgresql", cs, false, Options: kv);
        }

        // SQL Server detection
        if (keys.Contains("initial catalog") || keys.Contains("trustservercertificate") ||
            keys.Contains("integrated security") || keys.Contains("trusted_connection") ||
            keys.Contains("multipleactiveresultsets"))
        {
            return new ParsedConnectionInfo("mssql", cs, false, Options: kv);
        }

        // MySQL detection (MySqlConnector uses Server= and Port=3306 or Uid= / User ID= / Pwd= / AllowUserVariables)
        if (keys.Contains("server") || keys.Contains("uid") || keys.Contains("allowuservariables"))
        {
            if (kv.TryGetValue("port", out var portStr) && portStr == "5432")
            {
                return new ParsedConnectionInfo("postgresql", cs, false, Options: kv);
            }

            if (kv.TryGetValue("port", out var msPort) && msPort == "1433")
            {
                return new ParsedConnectionInfo("mssql", cs, false, Options: kv);
            }

            if (cs.Contains("mariadb", StringComparison.OrdinalIgnoreCase))
            {
                return new ParsedConnectionInfo("mariadb", cs, false, Options: kv);
            }

            return new ParsedConnectionInfo("mysql", cs, false, Options: kv);
        }

        // Fallback: filename ending in .db / .sqlite
        if (cs.EndsWith(".db", StringComparison.OrdinalIgnoreCase) ||
            cs.EndsWith(".sqlite", StringComparison.OrdinalIgnoreCase) ||
            cs.EndsWith(".sqlite3", StringComparison.OrdinalIgnoreCase))
        {
            return new ParsedConnectionInfo("sqlite", $"Data Source={cs}", false, Options: kv);
        }

        throw new ConfigurationException($"Could not detect database dialect from connection string '{cs}'. Specify an explicit dialect or use a JDBC URL.");
    }

    private static (string Host, int Port, string Database, string? Query) ParseHostPortDb(string remainder, int defaultPort)
    {
        var body = remainder.StartsWith("//", StringComparison.Ordinal) ? remainder[2..] : remainder;
        string? query = null;
        var qIdx = body.IndexOf('?');
        if (qIdx >= 0)
        {
            query = body[(qIdx + 1)..];
            body = body[..qIdx];
        }

        string hostPort;
        string database = string.Empty;
        var slashIdx = body.IndexOf('/');
        if (slashIdx >= 0)
        {
            hostPort = body[..slashIdx];
            database = body[(slashIdx + 1)..];
        }
        else
        {
            hostPort = body;
        }

        // Strip optional userinfo@ if present
        var atIdx = hostPort.LastIndexOf('@');
        if (atIdx >= 0)
        {
            hostPort = hostPort[(atIdx + 1)..];
        }

        string host = string.IsNullOrWhiteSpace(hostPort) ? "localhost" : hostPort;
        int port = defaultPort;

        if (hostPort.StartsWith('['))
        {
            // IPv6 [::1]:5432
            var endBracket = hostPort.IndexOf(']');
            if (endBracket > 0)
            {
                host = hostPort[1..endBracket];
                if (endBracket + 1 < hostPort.Length && hostPort[endBracket + 1] == ':' &&
                    int.TryParse(hostPort[(endBracket + 2)..], out var parsedV6Port))
                {
                    port = parsedV6Port;
                }
            }
        }
        else
        {
            var colonIdx = hostPort.LastIndexOf(':');
            if (colonIdx > 0 && int.TryParse(hostPort[(colonIdx + 1)..], out var parsedPort))
            {
                host = hostPort[..colonIdx];
                port = parsedPort;
            }
        }

        return (host, port, database, query);
    }

    private static Dictionary<string, string> ParseQueryParameters(string? query, char separator)
    {
        var dict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(query))
        {
            return dict;
        }

        var parts = query.Split(separator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        foreach (var part in parts)
        {
            var eqIdx = part.IndexOf('=');
            if (eqIdx <= 0)
            {
                continue;
            }

            var key = Uri.UnescapeDataString(part[..eqIdx].Trim());
            var value = Uri.UnescapeDataString(part[(eqIdx + 1)..].Trim());
            dict[key] = value;
        }

        return dict;
    }

    private static string? GetOption(IReadOnlyDictionary<string, string> options, string key) =>
        options.TryGetValue(key, out var val) ? val : null;

    private static void AppendMappedOption(
        StringBuilder sb,
        IReadOnlyDictionary<string, string> options,
        string jdbcKey,
        string adoKey,
        Func<string, string>? transform = null)
    {
        if (options.TryGetValue(jdbcKey, out var value) && !string.IsNullOrEmpty(value))
        {
            var finalVal = transform is not null ? transform(value) : value;
            sb.Append($";{adoKey}={finalVal}");
        }
    }

    private static string NormalizeDialect(string raw) => raw.Trim().ToLowerInvariant() switch
    {
        "postgres" or "postgresql" or "pg" or "pgsql" => "postgresql",
        "mssql" or "sqlserver" or "sql_server" or "tsql" => "mssql",
        "sqlite" or "sqlite3" => "sqlite",
        "mysql" or "mysql8" => "mysql",
        "mariadb" or "maria" => "mariadb",
        "oracle" or "orcl" => "oracle",
        "hsql" or "hsqldb" => "hsqldb",
        "cockroach" or "cockroachdb" or "crdb" => "cockroachdb",
        "fb" or "firebird" => "firebird",
        _ => raw.Trim().ToLowerInvariant()
    };
}
