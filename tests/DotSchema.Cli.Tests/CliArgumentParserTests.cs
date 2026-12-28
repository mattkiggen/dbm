using DotSchema.Core.Abstractions;
using DotSchema.Core.Exceptions;
using Xunit;

namespace DotSchema.Cli.Tests;

public sealed class CliArgumentParserTests
{
    [Fact]
    public void Parses_KebabCase_Flags_Into_Configuration()
    {
        var parser = new CliArgumentParser(
            environmentVariables: new Dictionary<string, string>(),
            fileExists: _ => false);

        var opts = parser.Parse([
            "update",
            "--target-url", "sqlite:app.db",
            "--username=sa",
            "--password", "secret",
            "--dialect=sqlite",
            "--changelog-file=db/main.xml",
            "--default-schema-name=main",
            "--default-catalog-name=cat",
            "--database-changelog-table-name=MY_CHANGELOG",
            "--database-changelog-lock-table-name=MY_LOCK",
            "--context-filter=prod,eu",
            "--label-filter=v2",
            "--reference-url=sqlite:ref.db",
            "--reference-username=ruser",
            "--reference-password=rpass",
            "--reference-dialect=sqlite",
            "--reference-default-schema-name=refschema",
            "--search-path=./migrations",
            "--output-file=out.sql",
            "--format=json",
            "--checks-settings-file=checks.yaml",
            "--log-level=debug",
            "--log-format=json",
            "--strict",
            "--dry-run",
            "--verbose",
            "-Denv=prod",
            "-D", "schema=custom",
            "--changelog-property=region=us-east",
            "--changelog-property", "team=core"
        ]);

        Assert.Equal("update", opts.CanonicalCommand);
        Assert.Equal("sqlite:app.db", opts.Configuration.Url);
        Assert.Equal("sa", opts.Configuration.Username);
        Assert.Equal("secret", opts.Configuration.Password);
        Assert.Equal("sqlite", opts.Configuration.Dialect);
        Assert.Equal("db/main.xml", opts.Configuration.ChangeLogFile);
        Assert.Equal("main", opts.Configuration.DefaultSchemaName);
        Assert.Equal("cat", opts.Configuration.DefaultCatalogName);
        Assert.Equal("MY_CHANGELOG", opts.Configuration.ChangeLogTableName);
        Assert.Equal("MY_LOCK", opts.Configuration.ChangeLogLockTableName);
        Assert.Equal("prod,eu", opts.Configuration.Contexts);
        Assert.Equal("v2", opts.Configuration.LabelFilter);
        Assert.Equal("sqlite:ref.db", opts.Configuration.ReferenceUrl);
        Assert.Equal("ruser", opts.Configuration.ReferenceUsername);
        Assert.Equal("rpass", opts.Configuration.ReferencePassword);
        Assert.Equal("sqlite", opts.Configuration.ReferenceDialect);
        Assert.Equal("refschema", opts.Configuration.ReferenceDefaultSchemaName);
        Assert.Equal("./migrations", opts.Configuration.SearchPath);
        Assert.Equal("out.sql", opts.Configuration.OutputFile);
        Assert.Equal("json", opts.Format);
        Assert.Equal("checks.yaml", opts.ChecksSettingsFile);
        Assert.Equal("debug", opts.LogLevel);
        Assert.Equal("json", opts.LogFormat);
        Assert.True(opts.Configuration.Strict);
        Assert.True(opts.Configuration.DryRun);
        Assert.True(opts.Verbose);
        Assert.Equal("prod", opts.Configuration.ChangeLogProperties["env"]);
        Assert.Equal("custom", opts.Configuration.ChangeLogProperties["schema"]);
        Assert.Equal("us-east", opts.Configuration.ChangeLogProperties["region"]);
        Assert.Equal("core", opts.Configuration.ChangeLogProperties["team"]);
    }

    [Fact]
    public void Parses_CamelCase_Liquibase_Aliases()
    {
        var parser = new CliArgumentParser(
            environmentVariables: new Dictionary<string, string>(),
            fileExists: _ => false);

        var opts = parser.Parse([
            "--changeLogFile=changelog.yaml",
            "--contexts=dev",
            "--labels=smoke",
            "--referenceUrl=sqlite:ref.db",
            "--diffTypes=tables,columns",
            "--changeSetId=10",
            "--changeSetAuthor=matt",
            "--changeSetPath=sub/01.xml",
            "--outputDirectory=docs",
            "--flowFile=flow.yaml",
            "updateSQL"
        ]);

        Assert.Equal("update-sql", opts.CanonicalCommand);
        Assert.Equal("changelog.yaml", opts.Configuration.ChangeLogFile);
        Assert.Equal("dev", opts.Configuration.Contexts);
        Assert.Equal("smoke", opts.Configuration.LabelFilter);
        Assert.Equal("sqlite:ref.db", opts.Configuration.ReferenceUrl);
        Assert.Equal("tables,columns", opts.DiffTypes);
        Assert.Equal("10", opts.ChangeSetId);
        Assert.Equal("matt", opts.ChangeSetAuthor);
        Assert.Equal("sub/01.xml", opts.ChangeSetPath);
        Assert.Equal("docs", opts.OutputDirectory);
        Assert.Equal("flow.yaml", opts.FlowFile);
    }

    [Fact]
    public void Enforces_Precedence_Cli_Over_DotSchemaEnv_Over_LiquibaseEnv_Over_DefaultsFile()
    {
        var files = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["/work/dotschema.properties"] = """
                url=sqlite:from-file.db
                username=file-user
                password=file-pass
                changeLogFile=file.xml
                parameter.p1=from-file
                parameter.p2=from-file
                parameter.p3=from-file
                parameter.p4=from-file
                """
        };

        var env = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["LIQUIBASE_COMMAND_URL"] = "sqlite:from-lb-env.db",
            ["LIQUIBASE_COMMAND_USERNAME"] = "lb-user",
            ["LIQUIBASE_COMMAND_PASSWORD"] = "lb-pass",
            ["LIQUIBASE_PARAMETER_p2"] = "from-lb-env",
            ["LIQUIBASE_PARAMETER_p3"] = "from-lb-env",
            ["LIQUIBASE_PARAMETER_p4"] = "from-lb-env",
            ["DOTSCHEMA_URL"] = "sqlite:from-ds-env.db",
            ["DOTSCHEMA_USERNAME"] = "ds-user",
            ["DOTSCHEMA_PARAMETER_p3"] = "from-ds-env",
            ["DOTSCHEMA_PARAMETER_p4"] = "from-ds-env"
        };

        var parser = new CliArgumentParser(
            environmentVariables: env,
            workingDirectory: "/work",
            fileExists: files.ContainsKey,
            readAllText: path => files[path]);

        var opts = parser.Parse(["update", "--url=sqlite:from-cli.db", "-Dp4=from-cli"]);

        Assert.Equal("sqlite:from-cli.db", opts.Configuration.Url);       // CLI wins
        Assert.Equal("ds-user", opts.Configuration.Username);              // DOTSCHEMA_* beats LIQUIBASE_*
        Assert.Equal("lb-pass", opts.Configuration.Password);              // LIQUIBASE_* beats file
        Assert.Equal("file.xml", opts.Configuration.ChangeLogFile);        // file used as fallback
        Assert.Equal("from-file", opts.Configuration.ChangeLogProperties["p1"]);
        Assert.Equal("from-lb-env", opts.Configuration.ChangeLogProperties["p2"]);
        Assert.Equal("from-ds-env", opts.Configuration.ChangeLogProperties["p3"]);
        Assert.Equal("from-cli", opts.Configuration.ChangeLogProperties["p4"]);
    }

    [Fact]
    public void Prefers_DotSchemaProperties_Over_LiquibaseProperties_And_Uses_Injected_Parser()
    {
        var files = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["/work/dotschema.properties"] = "custom-content-ds",
            ["/work/liquibase.properties"] = "custom-content-lb"
        };

        var stubParser = new RecordingPropertiesParser(content =>
        {
            Assert.Equal("custom-content-ds", content);
            return new Dictionary<string, string>
            {
                ["liquibase.command.url"] = "sqlite:injected.db",
                ["changelog-property.env"] = "staging"
            };
        });

        var parser = new CliArgumentParser(
            propertiesParser: stubParser,
            environmentVariables: new Dictionary<string, string>(),
            workingDirectory: "/work",
            fileExists: files.ContainsKey,
            readAllText: path => files[path]);

        var opts = parser.Parse(["status"]);

        Assert.Equal(1, stubParser.CallCount);
        Assert.Equal("sqlite:injected.db", opts.Configuration.Url);
        Assert.Equal("staging", opts.Configuration.ChangeLogProperties["env"]);
        Assert.Equal("/work/dotschema.properties", opts.Configuration.DefaultsFile);
    }

    [Fact]
    public void Discovers_LiquibaseProperties_When_DotSchemaProperties_Missing()
    {
        var files = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["/work/liquibase.properties"] = "url=sqlite:lb.db\nchangelog-lock-wait-time-in-minutes=2\n"
        };

        var parser = new CliArgumentParser(
            environmentVariables: new Dictionary<string, string>(),
            workingDirectory: "/work",
            fileExists: files.ContainsKey,
            readAllText: path => files[path]);

        var opts = parser.Parse(["validate"]);

        Assert.Equal("/work/liquibase.properties", opts.Configuration.DefaultsFile);
        Assert.Equal("sqlite:lb.db", opts.Configuration.Url);
        Assert.Equal(120, opts.Configuration.LockWaitTimeSeconds);
    }

    [Fact]
    public void Explicit_DefaultsFile_Missing_Throws_ConfigurationException()
    {
        var parser = new CliArgumentParser(
            environmentVariables: new Dictionary<string, string>(),
            fileExists: _ => false);

        Assert.Throws<ConfigurationException>(() => parser.Parse(["update", "--defaults-file=missing.properties"]));
    }

    [Fact]
    public void Boolean_Flag_Does_Not_Swallow_Command_Name()
    {
        var parser = new CliArgumentParser(
            environmentVariables: new Dictionary<string, string>(),
            fileExists: _ => false);

        var opts = parser.Parse(["--verbose", "--strict", "status"]);

        Assert.True(opts.Verbose);
        Assert.True(opts.Configuration.Strict);
        Assert.Equal("status", opts.CanonicalCommand);
    }

    [Fact]
    public void Unknown_Flag_And_Missing_Value_Throw()
    {
        var parser = new CliArgumentParser(
            environmentVariables: new Dictionary<string, string>(),
            fileExists: _ => false);

        Assert.Throws<ConfigurationException>(() => parser.Parse(["update", "--nonexistent-flag"]));
        Assert.Throws<ConfigurationException>(() => parser.Parse(["update", "--url"]));
        Assert.Throws<ConfigurationException>(() => parser.Parse(["update-count", "--count=abc"]));
        Assert.Throws<ConfigurationException>(() => parser.Parse(["update", "-Dnoequals"]));
        Assert.Throws<ConfigurationException>(() => parser.Parse(["update", "--strict=maybe"]));
    }

    [Fact]
    public void DoubleDash_Stops_Flag_Parsing()
    {
        var parser = new CliArgumentParser(
            environmentVariables: new Dictionary<string, string>(),
            fileExists: _ => false);

        var opts = parser.Parse(["tag", "--", "--weird-tag"]);

        Assert.Equal("tag", opts.CanonicalCommand);
        Assert.Single(opts.PositionalArgs);
        Assert.Equal("--weird-tag", opts.PositionalArgs[0]);
    }

    private sealed class RecordingPropertiesParser(Func<string, IReadOnlyDictionary<string, string>> handler)
        : IPropertiesFileParser
    {
        public int CallCount { get; private set; }

        public IReadOnlyDictionary<string, string> Parse(string content)
        {
            CallCount++;
            return handler(content);
        }
    }
}
