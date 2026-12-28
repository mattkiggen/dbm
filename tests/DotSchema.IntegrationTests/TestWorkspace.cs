using DotSchema.Cli;
using DotSchema.Core.Abstractions;
using DotSchema.Dialects;
using DotSchema.Engine;
using DotSchema.Parsers;

namespace DotSchema.IntegrationTests;

internal sealed class TestWorkspace : IDisposable
{
    public string RootDir { get; }
    public string DbPath { get; }
    public string SqliteUrl => $"jdbc:sqlite:{DbPath}";

    public ParserServices Parsers { get; }
    public DialectServices Dialects { get; }
    public IDotSchemaService Service { get; }

    public TestWorkspace()
    {
        RootDir = Path.Combine(Path.GetTempPath(), $"dotschema_it_{Guid.NewGuid():N}");
        Directory.CreateDirectory(RootDir);
        DbPath = Path.Combine(RootDir, "test.db");

        Parsers = DotSchemaParsersFactory.Create(RootDir);
        Dialects = DotSchemaDialectsFactory.Create();
        Service = DotSchemaEngineFactory.Create(Parsers, Dialects);
    }

    public string WriteFile(string relativePath, string content)
    {
        var full = Path.Combine(RootDir, relativePath);
        var dir = Path.GetDirectoryName(full);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }

        File.WriteAllText(full, content);
        return full;
    }

    public string NewTempDbUrl(string name = "other.db") =>
        $"jdbc:sqlite:{Path.Combine(RootDir, name)}";

    public DotSchemaConfiguration Config(
        string? changeLogFile = null,
        string? url = null,
        string? contexts = null,
        string? labels = null,
        string? referenceUrl = null,
        IReadOnlyDictionary<string, string>? properties = null,
        int lockWaitSeconds = 30) => new()
    {
        Url = url ?? SqliteUrl,
        ChangeLogFile = changeLogFile,
        Contexts = contexts,
        LabelFilter = labels,
        ReferenceUrl = referenceUrl,
        LockWaitTimeSeconds = lockWaitSeconds,
        LockPollRateSeconds = 1,
        ChangeLogProperties = properties ?? new Dictionary<string, string>(StringComparer.Ordinal)
    };

    public async Task<(int ExitCode, string Stdout, string Stderr)> RunCliAsync(
        string[] args,
        IReadOnlyDictionary<string, string>? envVars = null)
    {
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        var app = new CliApp(
            Service,
            stdout,
            stderr,
            Parsers.PropertiesFileParser,
            environmentVariables: envVars ?? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase),
            workingDirectory: RootDir);
        var code = await app.RunAsync(args);
        return (code, stdout.ToString(), stderr.ToString());
    }

    public async Task<object?> QueryScalarAsync(string sql, string? url = null)
    {
        var targetUrl = url ?? SqliteUrl;
        var driver = Dialects.DriverRegistry.GetDriver(targetUrl);
        await using var conn = driver.CreateConnection(targetUrl);
        await conn.OpenAsync();
        return await conn.ExecuteScalarAsync(sql);
    }

    public async Task<QueryResult> QueryAsync(string sql, string? url = null)
    {
        var targetUrl = url ?? SqliteUrl;
        var driver = Dialects.DriverRegistry.GetDriver(targetUrl);
        await using var conn = driver.CreateConnection(targetUrl);
        await conn.OpenAsync();
        return await conn.ExecuteQueryAsync(sql);
    }

    public async Task ExecuteRawAsync(string sql, string? url = null)
    {
        var targetUrl = url ?? SqliteUrl;
        var driver = Dialects.DriverRegistry.GetDriver(targetUrl);
        await using var conn = driver.CreateConnection(targetUrl);
        await conn.OpenAsync();
        await conn.ExecuteNonQueryAsync(sql);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(RootDir))
            {
                Directory.Delete(RootDir, recursive: true);
            }
        }
        catch
        {
            // Best-effort cleanup of temp SQLite files.
        }
    }
}
