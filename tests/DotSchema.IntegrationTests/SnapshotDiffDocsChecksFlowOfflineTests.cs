using System.Text.Json;
using DotSchema.Core.Abstractions;
using Xunit;

namespace DotSchema.IntegrationTests;

public sealed class SnapshotDiffDocsChecksFlowOfflineTests
{
    [Fact]
    public async Task Snapshot_Diff_DiffChangeLog_And_GenerateChangeLog_RoundTrip_Into_Fresh_SqliteDb()
    {
        using var ws = new TestWorkspace();

        var refUrl = ws.NewTempDbUrl("ref.db");
        var tgtUrl = ws.NewTempDbUrl("tgt.db");
        var freshUrl = ws.NewTempDbUrl("fresh.db");

        // Build reference DB with tables, indexes, unique constraint, and a view
        ws.WriteFile("ref_schema.xml", """
            <databaseChangeLog>
              <changeSet id="r1" author="dev">
                <createTable tableName="customers">
                  <column name="id" type="INT"><constraints primaryKey="true" nullable="false"/></column>
                  <column name="email" type="VARCHAR(255)"><constraints nullable="false" unique="true"/></column>
                  <column name="tier" type="VARCHAR(30)" defaultValue="standard"/>
                </createTable>
                <createIndex tableName="customers" indexName="idx_customers_tier">
                  <column name="tier"/>
                </createIndex>
              </changeSet>
              <changeSet id="r2" author="dev">
                <createView viewName="v_vip_customers">SELECT id, email FROM customers WHERE tier = 'vip'</createView>
              </changeSet>
            </databaseChangeLog>
            """);

        await ws.Service.UpdateAsync(new UpdateRequest(ws.Config("ref_schema.xml", refUrl)));

        // Target DB has only customers without tier column or view
        ws.WriteFile("tgt_schema.xml", """
            <databaseChangeLog>
              <changeSet id="t1" author="dev">
                <createTable tableName="customers">
                  <column name="id" type="INT"><constraints primaryKey="true" nullable="false"/></column>
                  <column name="email" type="VARCHAR(255)"><constraints nullable="false" unique="true"/></column>
                </createTable>
              </changeSet>
            </databaseChangeLog>
            """);
        await ws.Service.UpdateAsync(new UpdateRequest(ws.Config("tgt_schema.xml", tgtUrl)));

        // 1. snapshot (JSON)
        var snapRes = await ws.Service.SnapshotAsync(new SnapshotRequest(ws.Config(url: refUrl), Format: "json"));
        Assert.Equal("sqlite", snapRes.Snapshot.DialectName);
        using (var doc = JsonDocument.Parse(snapRes.FormattedOutput))
        {
            Assert.Equal("sqlite", doc.RootElement.GetProperty("dialectName").GetString());
        }

        // 2. diff (ref vs tgt)
        var diffCfg = ws.Config(url: tgtUrl, referenceUrl: refUrl);
        var diff = await ws.Service.DiffAsync(new DiffRequest(diffCfg));
        Assert.False(diff.AreEqual);
        Assert.Contains(diff.Changes, c => c.ObjectType == "column" && c.ObjectName == "tier");
        Assert.Contains(diff.Changes, c => c.ObjectType == "index" && c.ObjectName == "idx_customers_tier");
        Assert.Contains(diff.Changes, c => c.ObjectType == "view" && c.ObjectName == "v_vip_customers");

        // 3. diff-changelog -> apply to tgt -> diff should now show no column/index/view diffs
        var diffFile = Path.Combine(ws.RootDir, "diff_out.xml");
        var diffCl = await ws.Service.DiffChangeLogAsync(new DiffChangeLogRequest(diffCfg, diffFile, Author: "migrator"));
        Assert.True(File.Exists(diffFile));
        Assert.True(diffCl.ChangeSetCount >= 3);

        var applyDiff = await ws.Service.UpdateAsync(new UpdateRequest(ws.Config("diff_out.xml", tgtUrl)));
        Assert.True(applyDiff.Success);
        var diffAfter = await ws.Service.DiffAsync(new DiffRequest(diffCfg));
        Assert.True(diffAfter.AreEqual, $"Expected equal schemas after applying diff-changelog, remaining: {string.Join(", ", diffAfter.Changes.Select(c => $"{c.Kind}:{c.ObjectType}:{c.ObjectName}"))}");

        // 4. generate-changelog from ref -> replay into fresh DB -> diff ref vs fresh is equal!
        var genFile = Path.Combine(ws.RootDir, "generated.xml");
        var genRes = await ws.Service.GenerateChangeLogAsync(new GenerateChangeLogRequest(ws.Config(url: refUrl), genFile, Author: "gen"));
        Assert.True(File.Exists(genFile));
        Assert.True(genRes.ChangeSetCount >= 3);

        var replay = await ws.Service.UpdateAsync(new UpdateRequest(ws.Config("generated.xml", freshUrl)));
        Assert.True(replay.Success);

        var verifyFresh = await ws.Service.DiffAsync(new DiffRequest(ws.Config(url: freshUrl, referenceUrl: refUrl)));
        Assert.True(verifyFresh.AreEqual, $"Fresh DB round-trip differed: {string.Join(", ", verifyFresh.Changes.Select(c => $"{c.Kind}:{c.ObjectType}:{c.ObjectName}"))}");
    }

    [Fact]
    public async Task DbDoc_ChecksWithSettingsFile_And_FlowWithEndStage()
    {
        using var ws = new TestWorkspace();

        ws.WriteFile("app.xml", """
            <databaseChangeLog>
              <changeSet id="1" author="alice" contextFilter="dev" labels="v1">
                <comment>Create orders table</comment>
                <createTable tableName="orders">
                  <column name="id" type="INT"><constraints primaryKey="true" nullable="false"/></column>
                  <column name="total" type="DECIMAL(10,2)"/>
                </createTable>
              </changeSet>
              <changeSet id="2" author="bob" contextFilter="dev" labels="v1">
                <comment>Add status column</comment>
                <addColumn tableName="orders">
                  <column name="status" type="VARCHAR(32)"/>
                </addColumn>
              </changeSet>
            </databaseChangeLog>
            """);

        // Update 1 changeset so db-doc has both recent and pending changesets
        var cfg = ws.Config("app.xml");
        await ws.Service.UpdateCountAsync(new UpdateCountRequest(cfg, 1));

        // 1. db-doc
        var docDir = Path.Combine(ws.RootDir, "dbdoc");
        var docRes = await ws.Service.DbDocAsync(new DbDocRequest(cfg, docDir));
        Assert.True(docRes.GeneratedFiles.Count >= 9);
        Assert.True(File.Exists(Path.Combine(docDir, "index.html")));
        Assert.True(File.Exists(Path.Combine(docDir, "global", "stylesheet.css")));
        Assert.True(File.Exists(Path.Combine(docDir, "tables", "orders.html")));
        Assert.True(File.Exists(Path.Combine(docDir, "authors", "alice.html")));
        Assert.True(File.Exists(Path.Combine(docDir, "pending", "sql.html")));
        Assert.Contains("orders", File.ReadAllText(Path.Combine(docDir, "tables", "orders.html")));

        // 2. checks pass & fail + --checks-settings-file via CLI
        ws.WriteFile("bad_checks.xml", """
            <databaseChangeLog>
              <changeSet id="bad1" author="dev">
                <sql>DROP SCHEMA dangerous_schema;</sql>
              </changeSet>
            </databaseChangeLog>
            """);

        var (failCode, failOut, _) = await ws.RunCliAsync(["checks", "run", "--changelog-file=bad_checks.xml"]);
        Assert.Equal(1, failCode);
        Assert.Contains("NoDropSchemaWarn", failOut);

        var settingsPath = ws.WriteFile("checks.json", """{ "NoDropSchemaWarn": { "enabled": false } }""");
        var (passCode, passOut, _) = await ws.RunCliAsync([
            "checks-run",
            "--changelog-file=bad_checks.xml",
            $"--checks-settings-file={settingsPath}"
        ]);
        Assert.Equal(0, passCode);
        Assert.Contains("passed", passOut, StringComparison.OrdinalIgnoreCase);

        // 3. flow validate & execute with endStage (including conditional if + dotschema & liquibase action types)
        var flowPath = ws.WriteFile("deploy.flow.yaml", """
            globalArgs:
              changelog-file: app.xml
            stages:
              validateStage:
                actions:
                  - type: dotschema
                    command: validate
                  - type: liquibase
                    cmd: drop-all
                    if: "${RUN_DROP} == true"
              deployStage:
                actions:
                  - type: liquibase
                    command: update
            endStage:
              actions:
                - type: liquibase
                  command: status
            """);

        var flowVal = await ws.Service.FlowValidateAsync(new FlowRequest(cfg, flowPath));
        Assert.True(flowVal.IsValid, string.Join("; ", flowVal.Errors));

        var flowRes = await ws.Service.FlowAsync(new FlowRequest(
            cfg with { ChangeLogProperties = new Dictionary<string, string> { ["RUN_DROP"] = "false" } },
            flowPath));
        Assert.True(flowRes.Success);
        Assert.Equal(4, flowRes.Outcomes.Count);
        Assert.Contains("Skipped", flowRes.Outcomes[1].Message);
        Assert.Equal("endStage", flowRes.Outcomes[^1].StageName);
        Assert.Equal(0, (await ws.Service.StatusAsync(new StatusRequest(cfg))).PendingCount);
    }

    [Theory]
    [InlineData("postgresql", "SERIAL", "BIGINT")]
    [InlineData("mysql", "AUTO_INCREMENT", "DATETIME")]
    [InlineData("mssql", "IDENTITY", "NVARCHAR")]
    [InlineData("oracle", "VARCHAR2", "NUMBER")]
    public async Task OfflineMode_UpdateSql_And_Update_CsvTracking_AcrossMajorDialects(
        string dbms,
        string expectedToken1,
        string expectedToken2)
    {
        using var ws = new TestWorkspace();

        ws.WriteFile("offline_cl.xml", """
            <databaseChangeLog>
              <changeSet id="off-1" author="dev">
                <createTable tableName="widgets">
                  <column name="id" type="BIGINT" autoIncrement="true">
                    <constraints primaryKey="true" nullable="false"/>
                  </column>
                  <column name="title" type="NVARCHAR(120)">
                    <constraints nullable="false"/>
                  </column>
                  <column name="created_at" type="DATETIME"/>
                </createTable>
              </changeSet>
              <changeSet id="off-2" author="dev">
                <addColumn tableName="widgets">
                  <column name="price" type="DECIMAL(10,2)"/>
                </addColumn>
              </changeSet>
            </databaseChangeLog>
            """);

        var csvPath = Path.Combine(ws.RootDir, $"{dbms}_changelog.csv");
        var offlineUrl = $"offline:{dbms}?changeLogFile={csvPath}&outputLiquibaseSql=all";
        var cfg = ws.Config("offline_cl.xml", offlineUrl);

        // 1. update-sql emits dialect-specific DDL
        var sqlRes = await ws.Service.UpdateSqlAsync(new UpdateRequest(cfg));
        Assert.Equal(2, sqlRes.IncludedChangeSets.Count);
        Assert.Contains("CREATE TABLE", sqlRes.Sql, StringComparison.OrdinalIgnoreCase);
        Assert.True(
            sqlRes.Sql.Contains(expectedToken1, StringComparison.OrdinalIgnoreCase) ||
            sqlRes.Sql.Contains(expectedToken2, StringComparison.OrdinalIgnoreCase),
            $"Expected dialect '{dbms}' SQL to contain '{expectedToken1}' or '{expectedToken2}'. Actual:\n{sqlRes.Sql}");

        // 2. update-count=1 persists row 1 to CSV with ORDEREXECUTED=1
        var u1 = await ws.Service.UpdateCountAsync(new UpdateCountRequest(cfg, 1));
        Assert.True(u1.Success);
        Assert.True(File.Exists(csvPath));

        // 3. second update persists row 2 with ORDEREXECUTED=2 (verifies quoted MAX(ORDEREXECUTED) fix)
        var u2 = await ws.Service.UpdateAsync(new UpdateRequest(cfg));
        Assert.True(u2.Success);
        var hist = await ws.Service.HistoryAsync(cfg);
        Assert.Equal(2, hist.Deployments.Count);
        Assert.Equal([1, 2], hist.Deployments.Select(d => d.OrderExecuted));

        // 4. tag + rollback-count=1 + clear-checksums all work with quoted identifiers on offline CSV
        await ws.Service.TagAsync(new TagRequest(cfg, "v1"));
        Assert.True((await ws.Service.TagExistsAsync(new TagRequest(cfg, "v1"))).Exists);

        var rb = await ws.Service.RollbackCountAsync(new RollbackCountRequest(cfg, 1));
        Assert.True(rb.Success);
        Assert.Single((await ws.Service.HistoryAsync(cfg)).Deployments);

        await ws.Service.ClearChecksumsAsync(cfg);
        Assert.Null((await ws.Service.HistoryAsync(cfg)).Deployments[0].Md5Sum);
    }

    [Fact]
    public async Task ConvertChangeLog_Xml_To_Yaml_To_Json_To_Sql_And_CliPrecedence_InitProject()
    {
        using var ws = new TestWorkspace();

        var xmlPath = ws.WriteFile("source.xml", """
            <databaseChangeLog>
              <changeSet id="c1" author="alice" contextFilter="dev" labels="core">
                <comment>Create ledger table</comment>
                <createTable tableName="ledger">
                  <column name="id" type="INT"><constraints primaryKey="true" nullable="false"/></column>
                  <column name="amount" type="DECIMAL(10,2)"/>
                </createTable>
              </changeSet>
            </databaseChangeLog>
            """);

        var yamlPath = Path.Combine(ws.RootDir, "converted.yaml");
        var jsonPath = Path.Combine(ws.RootDir, "converted.json");
        var sqlPath = Path.Combine(ws.RootDir, "converted.sql");

        var cfg = ws.Config(xmlPath);
        var toYaml = await ws.Service.ConvertChangeLogAsync(new ConvertChangeLogRequest(cfg, xmlPath, yamlPath));
        Assert.Equal("yaml", toYaml.Format);
        Assert.True(File.Exists(yamlPath));

        var toJson = await ws.Service.ConvertChangeLogAsync(new ConvertChangeLogRequest(cfg, yamlPath, jsonPath));
        Assert.Equal("json", toJson.Format);
        Assert.True(File.Exists(jsonPath));

        var toSql = await ws.Service.ConvertChangeLogAsync(new ConvertChangeLogRequest(cfg, jsonPath, sqlPath));
        Assert.Equal("sql", toSql.Format);
        Assert.True(File.Exists(sqlPath));
        var sqlText = File.ReadAllText(sqlPath);
        Assert.Contains("--liquibase formatted sql", sqlText);
        Assert.Contains("--changeset alice:c1", sqlText);
        Assert.Contains("CREATE TABLE", sqlText, StringComparison.OrdinalIgnoreCase);

        // Execute the final converted SQL against a real SQLite DB
        var convDb = ws.NewTempDbUrl("converted.db");
        var applyConv = await ws.Service.UpdateAsync(new UpdateRequest(ws.Config("converted.sql", convDb)));
        Assert.True(applyConv.Success);
        Assert.Single(applyConv.ExecutedChangeSets);

        // CLI camelCase + kebab-case + properties file + env var + -D precedence
        ws.WriteFile("liquibase.properties", """
            changeLogFile=source.xml
            parameter.envTag=from_props
            """);
        ws.WriteFile("prop_cl.xml", """
            <databaseChangeLog>
              <changeSet id="p1" author="dev">
                <createTable tableName="t_${envTag}">
                  <column name="id" type="INT"/>
                </createTable>
              </changeSet>
            </databaseChangeLog>
            """);

        var precDb = ws.NewTempDbUrl("prec.db");
        var env = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["LIQUIBASE_URL"] = "jdbc:sqlite:wrong.db",
            ["DOTSCHEMA_URL"] = precDb,
            ["DOTSCHEMA_PARAMETER_envTag"] = "from_env"
        };

        // CLI -D overrides DOTSCHEMA_ env, which overrides LIQUIBASE_ env & properties file; camelCase --changeLogFile works
        var (exitCode, stdout, stderr) = await ws.RunCliAsync(
            ["update", "--changeLogFile=prop_cl.xml", "-DenvTag=from_cli"],
            env);
        Assert.Equal(0, exitCode);
        Assert.Empty(stderr);
        Assert.Contains("succeeded", stdout, StringComparison.OrdinalIgnoreCase);

        var intro = ws.Dialects.IntrospectorRegistry.GetByDialect("sqlite");
        var driver = ws.Dialects.DriverRegistry.GetDriver(precDb);
        await using var conn = driver.CreateConnection(precDb);
        await conn.OpenAsync();
        Assert.True(await intro.TableExistsAsync(conn, null, "t_from_cli"));

        // init project
        var initDir = Path.Combine(ws.RootDir, "newproj");
        var (initCode, initOut, initErr) = await ws.RunCliAsync(["init", "project", $"--project-dir={initDir}"]);
        Assert.Equal(0, initCode);
        Assert.Empty(initErr);
        Assert.Contains("Initialized", initOut);
        Assert.True(File.Exists(Path.Combine(initDir, "dotschema.properties")));
        Assert.True(File.Exists(Path.Combine(initDir, "changelog.xml")));
    }
}
