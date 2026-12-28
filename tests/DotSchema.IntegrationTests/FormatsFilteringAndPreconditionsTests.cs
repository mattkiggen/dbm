using DotSchema.Core.Abstractions;
using DotSchema.Core.Exceptions;
using DotSchema.Core.Model;
using Xunit;

namespace DotSchema.IntegrationTests;

public sealed class FormatsFilteringAndPreconditionsTests
{
    [Fact]
    public async Task AllFourFormats_Update_Status_History_Validate_EndToEnd_OnSqlite()
    {
        using var ws = new TestWorkspace();

        // 1. XML
        ws.WriteFile("changelog.xml", """
            <?xml version="1.0" encoding="UTF-8"?>
            <databaseChangeLog xmlns="http://www.liquibase.org/xml/ns/dbchangelog">
              <changeSet id="xml-1" author="alice">
                <comment>Create users table</comment>
                <createTable tableName="users_xml">
                  <column name="id" type="INT">
                    <constraints primaryKey="true" nullable="false"/>
                  </column>
                  <column name="email" type="VARCHAR(200)">
                    <constraints nullable="false" unique="true"/>
                  </column>
                </createTable>
              </changeSet>
              <changeSet id="xml-2" author="alice">
                <insert tableName="users_xml">
                  <column name="id" valueNumeric="1"/>
                  <column name="email" value="alice@example.com"/>
                </insert>
              </changeSet>
            </databaseChangeLog>
            """);

        // 2. YAML
        ws.WriteFile("changelog.yaml", """
            databaseChangeLog:
              - changeSet:
                  id: yaml-1
                  author: bob
                  comment: Create items table
                  changes:
                    - createTable:
                        tableName: items_yaml
                        columns:
                          - column:
                              name: id
                              type: INT
                              constraints:
                                primaryKey: true
                                nullable: false
                          - column:
                              name: title
                              type: VARCHAR(100)
                    - insert:
                        tableName: items_yaml
                        columns:
                          - column:
                              name: id
                              valueNumeric: 10
                          - column:
                              name: title
                              value: Widget
            """);

        // 3. JSON
        ws.WriteFile("changelog.json", """
            {
              "databaseChangeLog": [
                {
                  "changeSet": {
                    "id": "json-1",
                    "author": "carol",
                    "comment": "Create notes table",
                    "changes": [
                      {
                        "createTable": {
                          "tableName": "notes_json",
                          "columns": [
                            { "column": { "name": "id", "type": "INT", "constraints": { "primaryKey": true, "nullable": false } } },
                            { "column": { "name": "body", "type": "TEXT" } }
                          ]
                        }
                      },
                      {
                        "insert": {
                          "tableName": "notes_json",
                          "columns": [
                            { "column": { "name": "id", "valueNumeric": 1 } },
                            { "column": { "name": "body", "value": "hello json" } }
                          ]
                        }
                      }
                    ]
                  }
                }
              ]
            }
            """);

        // 4. Formatted SQL
        ws.WriteFile("changelog.sql", """
            --liquibase formatted sql

            --changeset dave:sql-1 labels:v1 contextFilter:dev
            --comment Create audit table
            CREATE TABLE audit_sql (id INTEGER PRIMARY KEY, msg TEXT NOT NULL);
            INSERT INTO audit_sql (id, msg) VALUES (1, 'bootstrapped');
            --rollback DROP TABLE audit_sql;
            """);

        var formats = new (string File, string DbName, string VerifySql, object Expected, int ExpectedCount)[]
        {
            ("changelog.xml", "xml.db", "SELECT email FROM users_xml WHERE id = 1", "alice@example.com", 2),
            ("changelog.yaml", "yaml.db", "SELECT title FROM items_yaml WHERE id = 10", "Widget", 1),
            ("changelog.json", "json.db", "SELECT body FROM notes_json WHERE id = 1", "hello json", 1),
            ("changelog.sql", "sql.db", "SELECT msg FROM audit_sql WHERE id = 1", "bootstrapped", 1)
        };

        foreach (var (file, dbName, verifySql, expected, expectedCount) in formats)
        {
            var url = ws.NewTempDbUrl(dbName);
            var cfg = ws.Config(file, url);

            // Status before update
            var preStatus = await ws.Service.StatusAsync(new StatusRequest(cfg, Verbose: true));
            Assert.Equal(expectedCount, preStatus.PendingCount);

            // Validate before update
            var preVal = await ws.Service.ValidateAsync(cfg);
            Assert.True(preVal.IsValid, string.Join("; ", preVal.Errors));

            // Update
            var update = await ws.Service.UpdateAsync(new UpdateRequest(cfg));
            Assert.True(update.Success);
            Assert.Equal(expectedCount, update.ExecutedChangeSets.Count);
            Assert.NotNull(update.DeploymentId);

            // Verify real SQLite data
            var actual = await ws.QueryScalarAsync(verifySql, url);
            Assert.Equal(expected, actual);

            // Status after update -> 0 pending
            var postStatus = await ws.Service.StatusAsync(new StatusRequest(cfg));
            Assert.Equal(0, postStatus.PendingCount);

            // History
            var history = await ws.Service.HistoryAsync(cfg);
            Assert.Equal(expectedCount, history.Deployments.Count);
            Assert.All(history.Deployments, d => Assert.Equal(ExecType.Executed, d.ExecType));

            // Validate after update (verifies checksums against DATABASECHANGELOG)
            var postVal = await ws.Service.ValidateAsync(cfg);
            Assert.True(postVal.IsValid, string.Join("; ", postVal.Errors));
        }
    }

    [Fact]
    public async Task Include_IncludeAll_PropertySubstitution_Context_Labels_And_Dbms_Filtering()
    {
        using var ws = new TestWorkspace();

        ws.WriteFile("vars.properties", "tbl_prefix=app_\nowner_col=created_by\n");
        ws.WriteFile("child/init.yaml", """
            databaseChangeLog:
              - changeSet:
                  id: inc-1
                  author: dev
                  labels: core
                  changes:
                    - createTable:
                        tableName: ${tbl_prefix}accounts
                        columns:
                          - column:
                              name: id
                              type: INT
                              constraints:
                                primaryKey: true
                          - column:
                              name: ${owner_col}
                              type: VARCHAR(64)
              - changeSet:
                  id: pg-only
                  author: dev
                  dbms: postgresql
                  changes:
                    - sql:
                        sql: CREATE TABLE should_not_exist_pg (id INT);
              - changeSet:
                  id: prod-only
                  author: dev
                  contextFilter: prod
                  changes:
                    - createTable:
                        tableName: prod_metrics
                        columns:
                          - column:
                              name: id
                              type: INT
              - changeSet:
                  id: feat-label
                  author: dev
                  labels: feature-x
                  changes:
                    - createTable:
                        tableName: feature_flags
                        columns:
                          - column:
                              name: id
                              type: INT
            """);

        ws.WriteFile("migrations/002_second.sql", """
            --liquibase formatted sql
            --changeset dev:all-2
            INSERT INTO ${tbl_prefix}accounts (id, ${owner_col}) VALUES (2, '${seed_user}');
            """);
        ws.WriteFile("migrations/001_first.sql", """
            --liquibase formatted sql
            --changeset dev:all-1
            INSERT INTO ${tbl_prefix}accounts (id, ${owner_col}) VALUES (1, 'first');
            """);
        ws.WriteFile("migrations/readme.txt", "ignored by endsWithFilter");

        ws.WriteFile("master.xml", """
            <databaseChangeLog>
              <property file="vars.properties"/>
              <property name="seed_user" value="from_changelog"/>
              <include file="child/init.yaml" relativeToChangelogFile="true"/>
              <includeAll path="migrations" relativeToChangelogFile="true" endsWithFilter=".sql" contextFilter="dev" labels="core"/>
            </databaseChangeLog>
            """);

        // CLI property overrides changelog property; context=dev, labels=core
        var cfg = ws.Config(
            "master.xml",
            contexts: "dev",
            labels: "core",
            properties: new Dictionary<string, string> { ["seed_user"] = "cli_override" });

        var res = await ws.Service.UpdateAsync(new UpdateRequest(cfg));
        Assert.True(res.Success);
        Assert.Equal(["inc-1", "all-1", "all-2"], res.ExecutedChangeSets.Select(c => c.Id));

        // Verify property substitution & ordering (001_first ran before 002_second)
        Assert.Equal("cli_override", await ws.QueryScalarAsync("SELECT created_by FROM app_accounts WHERE id = 2"));
        Assert.Equal("first", await ws.QueryScalarAsync("SELECT created_by FROM app_accounts WHERE id = 1"));

        // Verify filtered-out changesets did not create tables
        var intro = ws.Dialects.IntrospectorRegistry.GetByDialect("sqlite");
        var driver = ws.Dialects.DriverRegistry.GetDriver(ws.SqliteUrl);
        await using var conn = driver.CreateConnection(ws.SqliteUrl);
        await conn.OpenAsync();
        Assert.False(await intro.TableExistsAsync(conn, null, "should_not_exist_pg"));
        Assert.False(await intro.TableExistsAsync(conn, null, "prod_metrics"));
        Assert.False(await intro.TableExistsAsync(conn, null, "feature_flags"));
    }

    [Fact]
    public async Task Preconditions_TableExists_ColumnExists_SqlCheck_OnFailActions_And_NestedLogic()
    {
        using var ws = new TestWorkspace();

        ws.WriteFile("preconditions.xml", """
            <databaseChangeLog>
              <changeSet id="base" author="dev">
                <createTable tableName="products">
                  <column name="id" type="INT"><constraints primaryKey="true"/></column>
                  <column name="name" type="VARCHAR(100)"/>
                </createTable>
                <insert tableName="products">
                  <column name="id" valueNumeric="1"/>
                  <column name="name" value="Alpha"/>
                </insert>
              </changeSet>

              <!-- Passes via nested AND + OR + NOT + tableExists + columnExists + sqlCheck -->
              <changeSet id="nested-pass" author="dev">
                <preConditions onFail="HALT">
                  <and>
                    <tableExists tableName="products"/>
                    <columnExists tableName="products" columnName="name"/>
                    <or>
                      <tableExists tableName="nonexistent_table"/>
                      <sqlCheck expectedResult="1">SELECT COUNT(*) FROM products</sqlCheck>
                    </or>
                    <not>
                      <columnExists tableName="products" columnName="sku"/>
                    </not>
                  </and>
                </preConditions>
                <addColumn tableName="products">
                  <column name="sku" type="VARCHAR(50)"/>
                </addColumn>
              </changeSet>

              <!-- Fails with MARK_RAN: table already exists -> recorded as MARK_RAN, does not fail -->
              <changeSet id="mark-ran-cs" author="dev">
                <preConditions onFail="MARK_RAN">
                  <not>
                    <tableExists tableName="products"/>
                  </not>
                </preConditions>
                <createTable tableName="products">
                  <column name="id" type="INT"/>
                </createTable>
              </changeSet>

              <!-- Fails with CONTINUE: skipped without recording in DATABASECHANGELOG -->
              <changeSet id="continue-cs" author="dev">
                <preConditions onFail="CONTINUE">
                  <sqlCheck expectedResult="999">SELECT COUNT(*) FROM products</sqlCheck>
                </preConditions>
                <insert tableName="products">
                  <column name="id" valueNumeric="2"/>
                  <column name="name" value="ShouldSkip"/>
                </insert>
              </changeSet>
            </databaseChangeLog>
            """);

        var cfg = ws.Config("preconditions.xml");
        var res = await ws.Service.UpdateAsync(new UpdateRequest(cfg));
        Assert.True(res.Success);
        Assert.Equal(["base", "nested-pass"], res.ExecutedChangeSets.Select(c => c.Id));
        Assert.Contains(res.SkippedChangeSets, s => s.Id == "mark-ran-cs" && s.ExecType == ExecType.MarkRan);
        Assert.Contains(res.SkippedChangeSets, s => s.Id == "continue-cs" && s.ExecType == ExecType.Skipped);

        // Verify sku column was added and only 1 row exists
        Assert.Equal(1L, await ws.QueryScalarAsync("SELECT COUNT(*) FROM products"));
        var history = await ws.Service.HistoryAsync(cfg);
        Assert.Contains(history.Deployments, d => d.Id == "mark-ran-cs" && d.ExecType == ExecType.MarkRan);
        Assert.DoesNotContain(history.Deployments, d => d.Id == "continue-cs");

        // Verify HALT throws PreconditionFailedException
        ws.WriteFile("halt.xml", """
            <databaseChangeLog>
              <changeSet id="will-halt" author="dev">
                <preConditions onFail="HALT" onFailMessage="Expected empty table">
                  <sqlCheck expectedResult="0">SELECT COUNT(*) FROM products</sqlCheck>
                </preConditions>
                <sql>SELECT 1</sql>
              </changeSet>
            </databaseChangeLog>
            """);

        await Assert.ThrowsAsync<PreconditionFailedException>(() =>
            ws.Service.UpdateAsync(new UpdateRequest(ws.Config("halt.xml"))));
    }

    [Fact]
    public async Task ModifySql_ForwardAndRollback_And_LoadData_LoadUpdateData_Csv()
    {
        using var ws = new TestWorkspace();

        ws.WriteFile("data/users_initial.csv", """
            id,name,active
            1,Alice,true
            2,Bob,false
            """);

        ws.WriteFile("data/users_upsert.csv", """
            id,name,active
            2,Bob Updated,true
            3,Carol,true
            """);

        ws.WriteFile("modify_and_load.xml", """
            <databaseChangeLog>
              <modifySql dbms="sqlite">
                <prepend value="/* cl-level */ "/>
              </modifySql>

              <changeSet id="m1" author="dev">
                <createTable tableName="people_placeholder">
                  <column name="id" type="INT"><constraints primaryKey="true" nullable="false"/></column>
                  <column name="name" type="VARCHAR(100)"/>
                  <column name="active" type="BOOLEAN"/>
                </createTable>
                <modifySql dbms="sqlite" applyToRollback="true">
                  <replace replace="people_placeholder" with="people"/>
                </modifySql>
              </changeSet>

              <changeSet id="load1" author="dev">
                <loadData tableName="people" file="data/users_initial.csv" relativeToChangelogFile="true">
                  <column name="id" type="NUMERIC"/>
                  <column name="name" type="STRING"/>
                  <column name="active" type="BOOLEAN"/>
                </loadData>
              </changeSet>

              <changeSet id="load2" author="dev">
                <loadUpdateData tableName="people" primaryKey="id" file="data/users_upsert.csv" relativeToChangelogFile="true">
                  <column name="id" type="NUMERIC"/>
                  <column name="name" type="STRING"/>
                  <column name="active" type="BOOLEAN"/>
                </loadUpdateData>
              </changeSet>
            </databaseChangeLog>
            """);

        var cfg = ws.Config("modify_and_load.xml");

        // Verify changelog-level modifySql is applied ONCE (not duplicated!) and changeset replace works
        var sqlPreview = await ws.Service.UpdateSqlAsync(new UpdateRequest(cfg));
        Assert.Contains("/* cl-level */ CREATE TABLE people", sqlPreview.Sql);
        Assert.DoesNotContain("/* cl-level */ /* cl-level */", sqlPreview.Sql);

        // Execute live against SQLite
        var update = await ws.Service.UpdateAsync(new UpdateRequest(cfg));
        Assert.True(update.Success);
        Assert.Equal(3, update.ExecutedChangeSets.Count);

        // Verify loadData + loadUpdateData upsert results
        Assert.Equal(3L, await ws.QueryScalarAsync("SELECT COUNT(*) FROM people"));
        Assert.Equal("Alice", await ws.QueryScalarAsync("SELECT name FROM people WHERE id = 1"));
        Assert.Equal("Bob Updated", await ws.QueryScalarAsync("SELECT name FROM people WHERE id = 2"));
        Assert.Equal(1L, await ws.QueryScalarAsync("SELECT active FROM people WHERE id = 2"));
        Assert.Equal("Carol", await ws.QueryScalarAsync("SELECT name FROM people WHERE id = 3"));

        // Verify applyToRollback=true rewrites DROP TABLE people_placeholder -> DROP TABLE people
        var rbSql = await ws.Service.RollbackOneChangeSetSqlAsync(new RollbackOneChangeSetRequest(cfg, "m1", "dev"));
        Assert.Contains("DROP TABLE people", rbSql.Sql);
        Assert.DoesNotContain("people_placeholder", rbSql.Sql);
    }
}
