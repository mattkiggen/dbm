using DotSchema.Core.Changes;
using DotSchema.Core.Exceptions;
using DotSchema.Core.Expressions;
using DotSchema.Parsers.Formats;
using DotSchema.Parsers.Resources;
using Xunit;

namespace DotSchema.Parsers.Tests;

public sealed class LoaderAndFormatsTests : IDisposable
{
    private readonly string _tempDir;

    public LoaderAndFormatsTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"dotschema_parsers_test_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    [Fact]
    public void Factory_CreatesAllServicesAndSerializerRegistry()
    {
        var services = DotSchemaParsersFactory.Create(_tempDir);
        Assert.NotNull(services.ResourceAccessor);
        Assert.Equal(4, services.Parsers.Count);
        Assert.NotNull(services.ChangeLogLoader);
        Assert.NotNull(services.CsvReader);
        Assert.NotNull(services.PropertiesFileParser);
        Assert.NotNull(services.FlowFileParser);

        Assert.Equal("xml", services.SerializerRegistry.GetByFilePath("a.xml").Format);
        Assert.Equal("yaml", services.SerializerRegistry.GetByFilePath("a.yml").Format);
        Assert.Equal("json", services.SerializerRegistry.GetByFilePath("a.json").Format);
        Assert.Equal("sql", services.SerializerRegistry.GetByFormat("formatted-sql").Format);
    }

    [Fact]
    public void ChangeLogLoader_HandlesIncludeIncludeAllDepthFilterSortingAndInheritance()
    {
        var subDir = Path.Combine(_tempDir, "sql");
        var nestedDir = Path.Combine(subDir, "nested");
        Directory.CreateDirectory(nestedDir);

        File.WriteAllText(Path.Combine(_tempDir, "vars.properties"), "tbl=accounts\n");

        File.WriteAllText(Path.Combine(_tempDir, "root.xml"), """
            <databaseChangeLog>
                <property file="vars.properties"/>
                <property name="extra" value="active"/>
                <include file="child.yaml" relativeToChangelogFile="true" contextFilter="outer" labels="lblA"/>
                <includeAll path="sql" relativeToChangelogFile="true" endsWithFilter=".sql" maxDepth="0" contextFilter="batch" labels="sqlAll"/>
            </databaseChangeLog>
            """);

        File.WriteAllText(Path.Combine(_tempDir, "child.yaml"), """
            databaseChangeLog:
              - changeSet:
                  id: c1
                  author: dev
                  contextFilter: inner
                  labels: lblB
                  changes:
                    - createTable:
                        tableName: ${tbl}
                        columns:
                          - column:
                              name: ${extra}
                              type: INT
            """);

        File.WriteAllText(Path.Combine(subDir, "002.sql"), "--liquibase formatted sql\n--changeset dev:s2\nSELECT 2;");
        File.WriteAllText(Path.Combine(subDir, "001.sql"), "--liquibase formatted sql\n--changeset dev:s1\nSELECT 1;");
        File.WriteAllText(Path.Combine(subDir, "ignore.txt"), "not sql");
        File.WriteAllText(Path.Combine(nestedDir, "003.sql"), "--liquibase formatted sql\n--changeset dev:s3\nSELECT 3;");

        var services = DotSchemaParsersFactory.Create(_tempDir);
        var loaded = services.ChangeLogLoader.Load("root.xml", services.ResourceAccessor);

        // 1 from child.yaml + 2 from sql/ (nested excluded by maxDepth=0, ignore.txt excluded by endsWithFilter)
        Assert.Equal(3, loaded.ChangeSets.Count);
        Assert.Equal("c1", loaded.ChangeSets[0].Id);
        Assert.Equal("s1", loaded.ChangeSets[1].Id);
        Assert.Equal("s2", loaded.ChangeSets[2].Id);

        // Property substitution worked
        var ct = Assert.IsType<CreateTableChange>(loaded.ChangeSets[0].Changes[0]);
        Assert.Equal("accounts", ct.TableName);
        Assert.Equal("active", ct.Columns[0].Name);

        // Context and label inheritance
        Assert.Equal("(outer) AND (inner)", loaded.ChangeSets[0].Context);
        Assert.Equal("lblA,lblB", loaded.ChangeSets[0].Labels);
        Assert.Equal("batch", loaded.ChangeSets[1].Context);
        Assert.Equal("sqlAll", loaded.ChangeSets[1].Labels);
    }

    [Fact]
    public void ChangeLogLoader_DetectsCircularInclude()
    {
        File.WriteAllText(Path.Combine(_tempDir, "a.xml"), """
            <databaseChangeLog>
                <include file="b.xml" relativeToChangelogFile="true"/>
            </databaseChangeLog>
            """);
        File.WriteAllText(Path.Combine(_tempDir, "b.xml"), """
            <databaseChangeLog>
                <include file="a.xml" relativeToChangelogFile="true"/>
            </databaseChangeLog>
            """);

        var services = DotSchemaParsersFactory.Create(_tempDir);
        var ex = Assert.Throws<ChangeLogParseException>(() =>
            services.ChangeLogLoader.Load("a.xml", services.ResourceAccessor));
        Assert.Contains("Circular", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ChangeLogLoader_RespectsErrorIfMissingAndErrorIfMissingOrEmpty()
    {
        File.WriteAllText(Path.Combine(_tempDir, "ok.xml"), """
            <databaseChangeLog>
                <include file="missing.xml" relativeToChangelogFile="true" errorIfMissing="false"/>
                <includeAll path="empty_dir" relativeToChangelogFile="true" errorIfMissingOrEmpty="false"/>
            </databaseChangeLog>
            """);

        File.WriteAllText(Path.Combine(_tempDir, "fail_empty.xml"), """
            <databaseChangeLog>
                <includeAll path="empty_dir" relativeToChangelogFile="true" errorIfMissingOrEmpty="true"/>
            </databaseChangeLog>
            """);

        File.WriteAllText(Path.Combine(_tempDir, "fail_missing.xml"), """
            <databaseChangeLog>
                <include file="missing.xml" relativeToChangelogFile="true" errorIfMissing="true"/>
            </databaseChangeLog>
            """);

        var services = DotSchemaParsersFactory.Create(_tempDir);
        var ok = services.ChangeLogLoader.Load("ok.xml", services.ResourceAccessor);
        Assert.Empty(ok.ChangeSets);

        Assert.Throws<ChangeLogParseException>(() =>
            services.ChangeLogLoader.Load("fail_empty.xml", services.ResourceAccessor));
        Assert.Throws<ChangeLogParseException>(() =>
            services.ChangeLogLoader.Load("fail_missing.xml", services.ResourceAccessor));
    }

    [Fact]
    public void ChangeLogLoader_RespectsMinDepthAndPropertyPrecedence()
    {
        var dir = Path.Combine(_tempDir, "m");
        var deep = Path.Combine(dir, "sub");
        Directory.CreateDirectory(deep);

        File.WriteAllText(Path.Combine(dir, "top.sql"), "--liquibase formatted sql\n--changeset dev:top\nSELECT 1;");
        File.WriteAllText(Path.Combine(deep, "deep.sql"), "--liquibase formatted sql\n--changeset dev:deep\nCREATE TABLE ${t} (id INT);");
        File.WriteAllText(Path.Combine(_tempDir, "main.xml"), """
            <databaseChangeLog>
                <property name="t" value="from_changelog"/>
                <includeAll path="m" relativeToChangelogFile="true" minDepth="1" endsWithFilter=".sql"/>
            </databaseChangeLog>
            """);

        var services = DotSchemaParsersFactory.Create(_tempDir);
        var cliProps = new PropertySubstitutor(new Dictionary<string, string> { ["t"] = "from_cli" });
        var loaded = services.ChangeLogLoader.Load("main.xml", services.ResourceAccessor, cliProps);

        var cs = Assert.Single(loaded.ChangeSets);
        Assert.Equal("deep", cs.Id);
        var sql = Assert.IsType<SqlChange>(Assert.Single(cs.Changes));
        Assert.Equal("CREATE TABLE from_cli (id INT);", sql.Sql);
    }

    [Fact]
    public void ResourceAccessors_SearchPathAndComposite()
    {
        var dir1 = Path.Combine(_tempDir, "p1");
        var dir2 = Path.Combine(_tempDir, "p2");
        Directory.CreateDirectory(dir1);
        Directory.CreateDirectory(dir2);

        File.WriteAllText(Path.Combine(dir1, "a.txt"), "from1");
        File.WriteAllText(Path.Combine(dir2, "b.txt"), "from2");

        var search = new SearchPathResourceAccessor($"{dir1},{dir2}");
        Assert.True(search.Exists("a.txt"));
        Assert.True(search.Exists("b.txt"));
        Assert.Equal("from1", search.ReadAllText("a.txt"));
        Assert.Equal("from2", search.ReadAllText("b.txt"));

        var composite = new CompositeResourceAccessor(
            new FileSystemResourceAccessor(dir1),
            new FileSystemResourceAccessor(dir2));
        Assert.Equal(2, composite.ListFiles("").Count);
    }

    [Fact]
    public void Rfc4180CsvReader_HandlesQuotesCommentsNewlinesAndCustomSeparator()
    {
        var reader = new Rfc4180CsvReader();
        const string csv = "\uFEFF# header comment\n\nid;name;note\n1;'Alice';'hello; ''world''\nline2'\n\n2;'Bob';\n";

        var data = reader.Read(csv, separator: ';', quoteChar: '\'', commentLineStartsWith: "#");
        Assert.Equal(["id", "name", "note"], data.Headers);
        Assert.Equal(2, data.Rows.Count);
        Assert.Equal(["1", "Alice", "hello; 'world'\nline2"], data.Rows[0]);
        Assert.Equal(["2", "Bob", ""], data.Rows[1]);
    }

    [Fact]
    public void PropertiesFileParser_HandlesEscapingContinuationsAndParameters()
    {
        var parser = new PropertiesFileParser();
        const string props = """
            # Comment line
            ! Another comment
            changeLogFile: db/master.xml
            changelog-file=db/alt.xml
            url=jdbc\:sqlite\:test.db
            parameter.env = prod
            multiline = hello \
                world\nline2
            unicode = \u0041\u0042
            """;

        var map = parser.Parse(props);
        Assert.Equal("db/master.xml", map["changeLogFile"]);
        Assert.Equal("db/alt.xml", map["changelog-file"]);
        Assert.Equal("jdbc:sqlite:test.db", map["url"]);
        Assert.Equal("prod", map["parameter.env"]);
        Assert.Equal("hello world\nline2", map["multiline"]);
        Assert.Equal("AB", map["unicode"]);
    }

    [Fact]
    public void FlowFileParser_ParsesStagesActionsEndStageAndConditions()
    {
        var parser = new FlowFileParser();
        const string yaml = """
            globalArgs:
              changelogFile: master.xml
            stages:
              validateStage:
                actions:
                  - type: dotschema
                    command: validate
                    if: "${RUN_VALIDATE} == true"
                    cmdArgs:
                      verbose: "true"
              deployStage:
                actions:
                  - type: dotschema
                    command: update
                    globalArgs:
                      logLevel: INFO
            endStage:
              actions:
                - type: dotschema
                  command: status
            """;

        var flow = parser.Parse(yaml, "deploy.flow.yaml");
        Assert.Equal("deploy.flow.yaml", flow.FilePath);
        Assert.Equal("master.xml", flow.GlobalArgs["changelogFile"]);
        Assert.Equal(2, flow.Stages.Count);
        Assert.Equal("validateStage", flow.Stages[0].Name);
        Assert.Equal("validate", flow.Stages[0].Actions[0].Command);
        Assert.Equal("${RUN_VALIDATE} == true", flow.Stages[0].Actions[0].IfCondition);
        Assert.Equal("true", flow.Stages[0].Actions[0].CmdArgs["verbose"]);
        Assert.Equal("INFO", flow.Stages[1].Actions[0].GlobalArgs["logLevel"]);
        Assert.NotNull(flow.EndStage);
        Assert.Equal("status", flow.EndStage!.Actions[0].Command);
    }

    [Fact]
    public void FlowFileParser_SupportsCmdAlias()
    {
        var parser = new FlowFileParser();
        const string yaml = """
            stages:
              default:
                actions:
                  - type: liquibase
                    cmd: update
            """;

        var flow = parser.Parse(yaml, "cmd.flow.yaml");
        Assert.Equal("update", flow.Stages[0].Actions[0].Command);
    }

    [Fact]
    public void ChangeLogLoader_ScopesModifySqlToLocalChangeSetsWithoutDuplicatingOrLeaking()
    {
        File.WriteAllText(Path.Combine(_tempDir, "parent.xml"), """
            <databaseChangeLog>
                <modifySql><append value=" /* parent */"/></modifySql>
                <changeSet id="p1" author="dev">
                    <sql>SELECT 1;</sql>
                </changeSet>
                <include file="child.xml" relativeToChangelogFile="true"/>
            </databaseChangeLog>
            """);

        File.WriteAllText(Path.Combine(_tempDir, "child.xml"), """
            <databaseChangeLog>
                <modifySql><append value=" /* child */"/></modifySql>
                <changeSet id="c1" author="dev">
                    <sql>SELECT 2;</sql>
                </changeSet>
            </databaseChangeLog>
            """);

        var services = DotSchemaParsersFactory.Create(_tempDir);
        var loaded = services.ChangeLogLoader.Load("parent.xml", services.ResourceAccessor);

        Assert.Empty(loaded.ModifySqlRules);
        Assert.Equal(2, loaded.ChangeSets.Count);
        var pRule = Assert.Single(loaded.ChangeSets[0].ModifySqlRules);
        Assert.Equal(" /* parent */", pRule.Value);
        var cRule = Assert.Single(loaded.ChangeSets[1].ModifySqlRules);
        Assert.Equal(" /* child */", cRule.Value);
    }
}
