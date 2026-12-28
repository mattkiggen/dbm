using System.Globalization;
using System.Text;
using DotSchema.Core.Changes;
using DotSchema.Core.Expressions;
using DotSchema.Core.Model;

namespace DotSchema.Benchmarks;

internal static class WorkloadGenerators
{
    public static List<ChangeSet> GenerateChangeSets(int count, string filePath = "bench_changelog.xml")
    {
        var list = new List<ChangeSet>(count);
        for (var i = 0; i < count; i++)
        {
            var tableIdx = i / 4;
            var tableName = string.Create(CultureInfo.InvariantCulture, $"bench_tbl_{tableIdx:D4}");
            var id = string.Create(CultureInfo.InvariantCulture, $"cs-{i + 1:D5}");
            var author = (i % 4) switch
            {
                0 => "alice",
                1 => "bob",
                2 => "carol",
                _ => "dave"
            };

            ChangeBase change = (i % 5) switch
            {
                0 => new CreateTableChange
                {
                    TableName = tableName,
                    Remarks = "Generated benchmark table",
                    Columns =
                    [
                        new ColumnConfig
                        {
                            Name = "id",
                            Type = "BIGINT",
                            Constraints = new ConstraintsConfig { PrimaryKey = true, Nullable = false }
                        },
                        new ColumnConfig
                        {
                            Name = "code",
                            Type = "VARCHAR(64)",
                            Constraints = new ConstraintsConfig { Nullable = false, Unique = true }
                        },
                        new ColumnConfig
                        {
                            Name = "amount",
                            Type = "DECIMAL(12,2)",
                            DefaultValueNumeric = "0"
                        },
                        new ColumnConfig
                        {
                            Name = "active",
                            Type = "BOOLEAN",
                            DefaultValueBoolean = true
                        }
                    ]
                },
                1 => new AddColumnChange
                {
                    TableName = tableName,
                    Columns =
                    [
                        new ColumnConfig
                        {
                            Name = string.Create(CultureInfo.InvariantCulture, $"extra_col_{i}"),
                            Type = "VARCHAR(128)",
                            DefaultValue = "pending"
                        }
                    ]
                },
                2 => new CreateIndexChange
                {
                    TableName = tableName,
                    IndexName = string.Create(CultureInfo.InvariantCulture, $"idx_{tableName}_{i}"),
                    Unique = false,
                    Columns = [new ColumnConfig { Name = "code" }]
                },
                3 => new InsertChange
                {
                    TableName = tableName,
                    Columns =
                    [
                        new ColumnConfig { Name = "id", ValueNumeric = (i + 1).ToString(CultureInfo.InvariantCulture) },
                        new ColumnConfig { Name = "code", Value = string.Create(CultureInfo.InvariantCulture, $"CODE-{i:D5}") },
                        new ColumnConfig { Name = "amount", ValueNumeric = "123.45" },
                        new ColumnConfig { Name = "active", ValueBoolean = true }
                    ]
                },
                _ => new SqlChange
                {
                    Sql = string.Create(CultureInfo.InvariantCulture, $"UPDATE {tableName} SET active = 1 WHERE id = {i + 1};"),
                    SplitStatements = true,
                    StripComments = true
                }
            };

            IReadOnlyList<ModifySqlRule> modifySql = (i % 10 == 0)
                ? [new ModifySqlRule { Mode = ModifySqlMode.Append, Value = " /* bench */", Dbms = "sqlite,postgresql" }]
                : [];

            list.Add(new ChangeSet
            {
                Id = id,
                Author = author,
                FilePath = filePath,
                Context = (i % 3 == 0) ? "dev,prod" : null,
                Labels = (i % 2 == 0) ? "v1,bench" : null,
                Comment = (i % 4 != 3) ? string.Create(CultureInfo.InvariantCulture, $"Benchmark changeSet {i + 1}") : null,
                Changes = [change],
                ModifySqlRules = modifySql
            });
        }

        return list;
    }

    public static string GenerateComplexSqlScript(int statementCount)
    {
        var sb = new StringBuilder(statementCount * 110);
        for (var i = 0; i < statementCount; i++)
        {
            switch (i % 5)
            {
                case 0:
                    sb.Append("-- single-line comment ; not a delimiter #");
                    sb.Append(i);
                    sb.AppendLine();
                    sb.Append("CREATE TABLE \"tbl_");
                    sb.Append(i);
                    sb.AppendLine("\" (id BIGINT PRIMARY KEY, name VARCHAR(100) DEFAULT 'a;b''c', note TEXT);");
                    break;
                case 1:
                    sb.Append("/* block comment ; /* nested ; comment */ end */ INSERT INTO tbl_");
                    sb.Append(i - 1);
                    sb.Append(" (id, name, note) VALUES (");
                    sb.Append(i);
                    sb.AppendLine(", 'O''Brien; semi', 'line1\nline2;still string');");
                    break;
                case 2:
                    sb.Append("CREATE OR REPLACE FUNCTION fn_bench_");
                    sb.Append(i);
                    sb.AppendLine("() RETURNS INT AS $$");
                    sb.AppendLine("DECLARE v INT := 1;");
                    sb.AppendLine("BEGIN");
                    sb.Append("  v := v + ");
                    sb.Append(i);
                    sb.AppendLine(";");
                    sb.AppendLine("  RETURN v;");
                    sb.AppendLine("END;");
                    sb.AppendLine("$$ LANGUAGE plpgsql;");
                    break;
                case 3:
                    sb.Append("CREATE OR REPLACE FUNCTION fn_tag_");
                    sb.Append(i);
                    sb.AppendLine("() RETURNS TEXT AS $body$");
                    sb.AppendLine("BEGIN RETURN 'tagged;string;'; END;");
                    sb.AppendLine("$body$ LANGUAGE plpgsql;");
                    break;
                default:
                    sb.Append("UPDATE tbl_");
                    sb.Append(i - 4);
                    sb.Append(" SET note = 'updated;value;");
                    sb.Append(i);
                    sb.Append("' /* inline ; comment */ WHERE id = ");
                    sb.Append(i);
                    sb.AppendLine(";");
                    break;
            }
        }

        return sb.ToString();
    }

    public static (PropertySubstitutor Root, string[] Inputs) GeneratePropertySubstitutionWorkload(int stringCount)
    {
        var cli = new Dictionary<string, string>(StringComparer.Ordinal);
        var env = new Dictionary<string, string>(StringComparer.Ordinal);
        var defaults = new Dictionary<string, string>(StringComparer.Ordinal);
        var changeLog = new Dictionary<string, string>(StringComparer.Ordinal);

        for (var i = 0; i < 10; i++)
        {
            cli[$"cli_key_{i}"] = $"cli_val_{i}";
        }

        for (var i = 0; i < 40; i++)
        {
            env[$"ENV_VAR_{i}"] = $"env_val_{i}";
        }

        for (var i = 0; i < 20; i++)
        {
            defaults[$"def_key_{i}"] = $"def_val_{i}";
        }

        for (var i = 0; i < 30; i++)
        {
            changeLog[$"cl_key_{i}"] = $"cl_val_{i}";
        }

        changeLog["schema"] = "app_${cli_key_0}";
        changeLog["table_prefix"] = "${schema}_tbl";
        changeLog["owner"] = "${ENV_VAR_1}";

        var root = new PropertySubstitutor(cli, env, defaults, changeLog);

        var inputs = new string[stringCount];
        for (var i = 0; i < stringCount; i++)
        {
            inputs[i] = (i % 10) switch
            {
                0 or 1 or 2 or 3 or 4 or 5 =>
                    string.Create(CultureInfo.InvariantCulture, $"CREATE INDEX idx_plain_{i} ON orders (customer_id, created_at)"),
                6 =>
                    string.Create(CultureInfo.InvariantCulture, $"CREATE TABLE ${{cli_key_{i % 10}}}.orders_{i} (id BIGINT PRIMARY KEY)"),
                7 =>
                    string.Create(CultureInfo.InvariantCulture, $"INSERT INTO ${{def_key_{i % 20}}} (owner, tag) VALUES ('${{ENV_VAR_{i % 40}}}', '${{local_tag}}')"),
                8 =>
                    string.Create(CultureInfo.InvariantCulture, $"ALTER TABLE ${{cl_key_{i % 30}}}_items ADD COLUMN ref_${{local_idx}} VARCHAR(64)"),
                _ =>
                    string.Create(CultureInfo.InvariantCulture, $"GRANT SELECT ON ${{table_prefix}}_{i} TO ${{owner}}")
            };
        }

        return (root, inputs);
    }

    public static string GenerateXmlChangeLog(int changeSetCount, bool forSqliteExecution = false)
    {
        var sb = new StringBuilder(changeSetCount * 360);
        sb.AppendLine("""<?xml version="1.0" encoding="UTF-8"?>""");
        sb.AppendLine("<databaseChangeLog>");

        for (var i = 0; i < changeSetCount; i++)
        {
            var cycle = i / 4;
            var step = i % 4;
            var tableName = string.Create(CultureInfo.InvariantCulture, $"bench_t_{cycle:D4}");
            var csId = string.Create(CultureInfo.InvariantCulture, $"cs-{i + 1:D5}");
            var author = (i % 2 == 0) ? "alice" : "bob";

            sb.Append("  <changeSet id=\"");
            sb.Append(csId);
            sb.Append("\" author=\"");
            sb.Append(author);
            sb.Append("\" contextFilter=\"bench\" labels=\"v1\">");
            sb.AppendLine();

            if (!forSqliteExecution && step == 0)
            {
                sb.Append("    <comment>Create table ");
                sb.Append(tableName);
                sb.AppendLine("</comment>");
            }

            switch (step)
            {
                case 0:
                    sb.Append("    <createTable tableName=\"");
                    sb.Append(tableName);
                    sb.AppendLine("\">");
                    sb.AppendLine("""      <column name="id" type="INT"><constraints primaryKey="true" nullable="false"/></column>""");
                    sb.AppendLine("""      <column name="code" type="VARCHAR(64)"><constraints nullable="false"/></column>""");
                    sb.AppendLine("""      <column name="amount" type="DECIMAL(10,2)" defaultValueNumeric="0"/>""");
                    sb.AppendLine("""      <column name="active" type="BOOLEAN" defaultValueBoolean="true"/>""");
                    sb.AppendLine("    </createTable>");
                    break;
                case 1:
                    sb.Append("    <addColumn tableName=\"");
                    sb.Append(tableName);
                    sb.AppendLine("\">");
                    sb.AppendLine("""      <column name="notes" type="VARCHAR(255)" defaultValue="init"/>""");
                    sb.AppendLine("    </addColumn>");
                    break;
                case 2:
                    sb.Append("    <createIndex tableName=\"");
                    sb.Append(tableName);
                    sb.Append("\" indexName=\"idx_");
                    sb.Append(tableName);
                    sb.AppendLine("_code\">");
                    sb.AppendLine("""      <column name="code"/>""");
                    sb.AppendLine("    </createIndex>");
                    break;
                default:
                    sb.Append("    <insert tableName=\"");
                    sb.Append(tableName);
                    sb.AppendLine("\">");
                    sb.Append("      <column name=\"id\" valueNumeric=\"");
                    sb.Append(cycle + 1);
                    sb.AppendLine("\"/>");
                    sb.Append("      <column name=\"code\" value=\"CODE-");
                    sb.Append(cycle);
                    sb.AppendLine("\"/>");
                    sb.AppendLine("""      <column name="amount" valueNumeric="42.50"/>""");
                    sb.AppendLine("""      <column name="active" valueBoolean="true"/>""");
                    sb.AppendLine("""      <column name="notes" value="seeded"/>""");
                    sb.AppendLine("    </insert>");
                    break;
            }

            sb.AppendLine("  </changeSet>");
        }

        sb.AppendLine("</databaseChangeLog>");
        return sb.ToString();
    }

    public static string GenerateYamlChangeLog(int changeSetCount)
    {
        var sb = new StringBuilder(changeSetCount * 380);
        sb.AppendLine("databaseChangeLog:");

        for (var i = 0; i < changeSetCount; i++)
        {
            var cycle = i / 4;
            var step = i % 4;
            var tableName = string.Create(CultureInfo.InvariantCulture, $"bench_t_{cycle:D4}");

            sb.AppendLine("  - changeSet:");
            sb.Append("      id: cs-");
            sb.AppendLine(string.Create(CultureInfo.InvariantCulture, $"{i + 1:D5}"));
            sb.Append("      author: ");
            sb.AppendLine(i % 2 == 0 ? "alice" : "bob");
            sb.AppendLine("      contextFilter: bench");
            sb.AppendLine("      labels: v1");
            sb.AppendLine("      changes:");

            switch (step)
            {
                case 0:
                    sb.AppendLine("        - createTable:");
                    sb.Append("            tableName: ");
                    sb.AppendLine(tableName);
                    sb.AppendLine("            columns:");
                    sb.AppendLine("              - column:");
                    sb.AppendLine("                  name: id");
                    sb.AppendLine("                  type: INT");
                    sb.AppendLine("                  constraints:");
                    sb.AppendLine("                    primaryKey: true");
                    sb.AppendLine("                    nullable: false");
                    sb.AppendLine("              - column:");
                    sb.AppendLine("                  name: code");
                    sb.AppendLine("                  type: VARCHAR(64)");
                    sb.AppendLine("                  constraints:");
                    sb.AppendLine("                    nullable: false");
                    sb.AppendLine("              - column:");
                    sb.AppendLine("                  name: amount");
                    sb.AppendLine("                  type: DECIMAL(10,2)");
                    sb.AppendLine("                  defaultValueNumeric: 0");
                    sb.AppendLine("              - column:");
                    sb.AppendLine("                  name: active");
                    sb.AppendLine("                  type: BOOLEAN");
                    sb.AppendLine("                  defaultValueBoolean: true");
                    break;
                case 1:
                    sb.AppendLine("        - addColumn:");
                    sb.Append("            tableName: ");
                    sb.AppendLine(tableName);
                    sb.AppendLine("            columns:");
                    sb.AppendLine("              - column:");
                    sb.AppendLine("                  name: notes");
                    sb.AppendLine("                  type: VARCHAR(255)");
                    sb.AppendLine("                  defaultValue: init");
                    break;
                case 2:
                    sb.AppendLine("        - createIndex:");
                    sb.Append("            tableName: ");
                    sb.AppendLine(tableName);
                    sb.Append("            indexName: idx_");
                    sb.Append(tableName);
                    sb.AppendLine("_code");
                    sb.AppendLine("            columns:");
                    sb.AppendLine("              - column:");
                    sb.AppendLine("                  name: code");
                    break;
                default:
                    sb.AppendLine("        - insert:");
                    sb.Append("            tableName: ");
                    sb.AppendLine(tableName);
                    sb.AppendLine("            columns:");
                    sb.AppendLine("              - column:");
                    sb.AppendLine("                  name: id");
                    sb.Append("                  valueNumeric: ");
                    sb.AppendLine((cycle + 1).ToString(CultureInfo.InvariantCulture));
                    sb.AppendLine("              - column:");
                    sb.AppendLine("                  name: code");
                    sb.Append("                  value: CODE-");
                    sb.AppendLine(cycle.ToString(CultureInfo.InvariantCulture));
                    sb.AppendLine("              - column:");
                    sb.AppendLine("                  name: active");
                    sb.AppendLine("                  valueBoolean: true");
                    break;
            }
        }

        return sb.ToString();
    }

    public static string GenerateJsonChangeLog(int changeSetCount)
    {
        var sb = new StringBuilder(changeSetCount * 420);
        sb.AppendLine("""{ "databaseChangeLog": [""");

        for (var i = 0; i < changeSetCount; i++)
        {
            var cycle = i / 4;
            var step = i % 4;
            var tableName = string.Create(CultureInfo.InvariantCulture, $"bench_t_{cycle:D4}");
            var comma = i < changeSetCount - 1 ? "," : "";
            var author = i % 2 == 0 ? "alice" : "bob";

            sb.Append(string.Create(CultureInfo.InvariantCulture, $$$"""  {"changeSet":{"id":"cs-{{{i + 1:D5}}}","author":"{{{author}}}","contextFilter":"bench","labels":"v1","changes":["""));
            switch (step)
            {
                case 0:
                    sb.Append(string.Create(CultureInfo.InvariantCulture, $$$$"""{"createTable":{"tableName":"{{{{tableName}}}}","columns":[{"column":{"name":"id","type":"INT","constraints":{"primaryKey":true,"nullable":false}}},{"column":{"name":"code","type":"VARCHAR(64)","constraints":{"nullable":false}}},{"column":{"name":"amount","type":"DECIMAL(10,2)","defaultValueNumeric":"0"}},{"column":{"name":"active","type":"BOOLEAN","defaultValueBoolean":true}}]}}""" ));
                    break;
                case 1:
                    sb.Append(string.Create(CultureInfo.InvariantCulture, $$$$"""{"addColumn":{"tableName":"{{{{tableName}}}}","columns":[{"column":{"name":"notes","type":"VARCHAR(255)","defaultValue":"init"}}]}}""" ));
                    break;
                case 2:
                    sb.Append(string.Create(CultureInfo.InvariantCulture, $$$$"""{"createIndex":{"tableName":"{{{{tableName}}}}","indexName":"idx_{{{{tableName}}}}_code","columns":[{"column":{"name":"code"}}]}}""" ));
                    break;
                default:
                    sb.Append(string.Create(CultureInfo.InvariantCulture, $$$$"""{"insert":{"tableName":"{{{{tableName}}}}","columns":[{"column":{"name":"id","valueNumeric":"{{{{cycle + 1}}}}"}},{"column":{"name":"code","value":"CODE-{{{{cycle}}}}"}},{"column":{"name":"active","valueBoolean":true}}]}}""" ));
                    break;
            }

            sb.Append("]}}");
            sb.AppendLine(comma);
        }

        sb.AppendLine("]}");
        return sb.ToString();
    }

    public static string GenerateFormattedSqlChangeLog(int changeSetCount)
    {
        var sb = new StringBuilder(changeSetCount * 220);
        sb.AppendLine("--liquibase formatted sql");
        sb.AppendLine();

        for (var i = 0; i < changeSetCount; i++)
        {
            var cycle = i / 4;
            var step = i % 4;
            var tableName = string.Create(CultureInfo.InvariantCulture, $"bench_t_{cycle:D4}");
            var author = i % 2 == 0 ? "alice" : "bob";

            sb.Append(string.Create(CultureInfo.InvariantCulture, $"--changeset {author}:cs-{i + 1:D5} context:bench labels:v1\n"));
            sb.Append(string.Create(CultureInfo.InvariantCulture, $"--comment Benchmark SQL step {i + 1}\n"));

            switch (step)
            {
                case 0:
                    sb.AppendLine($"CREATE TABLE {tableName} (id INT PRIMARY KEY NOT NULL, code VARCHAR(64) NOT NULL, amount DECIMAL(10,2) DEFAULT 0, active BOOLEAN DEFAULT TRUE);");
                    sb.AppendLine($"--rollback DROP TABLE {tableName};");
                    break;
                case 1:
                    sb.AppendLine($"ALTER TABLE {tableName} ADD COLUMN notes VARCHAR(255) DEFAULT 'init';");
                    sb.AppendLine($"--rollback ALTER TABLE {tableName} DROP COLUMN notes;");
                    break;
                case 2:
                    sb.AppendLine($"CREATE INDEX idx_{tableName}_code ON {tableName} (code);");
                    sb.AppendLine($"--rollback DROP INDEX idx_{tableName}_code;");
                    break;
                default:
                    sb.AppendLine(string.Create(CultureInfo.InvariantCulture, $"INSERT INTO {tableName} (id, code, amount, active, notes) VALUES ({cycle + 1}, 'CODE-{cycle}', 42.50, 1, 'seeded');"));
                    sb.AppendLine(string.Create(CultureInfo.InvariantCulture, $"--rollback DELETE FROM {tableName} WHERE id = {cycle + 1};"));
                    break;
            }

            sb.AppendLine();
        }

        return sb.ToString();
    }

    public static string GenerateCsvContent(int rowCount, bool includeComments = true)
    {
        var sb = new StringBuilder(rowCount * 76);
        sb.Append("id,code,name,description,amount,active\r\n");

        for (var i = 1; i <= rowCount; i++)
        {
            if (includeComments && i % 1000 == 0)
            {
                sb.Append("# benchmark comment row ");
                sb.Append(i);
                sb.Append("\r\n");
            }

            sb.Append(i);
            sb.Append(",CODE-");
            sb.Append(i);
            sb.Append(',');

            if (i % 3 == 0)
            {
                sb.Append("\"Item, \"\"Quoted\"\" #");
                sb.Append(i);
                sb.Append('"');
            }
            else
            {
                sb.Append("Item_");
                sb.Append(i);
            }

            sb.Append(',');

            if (i % 5 == 0)
            {
                sb.Append("\"Description with, comma and \"\"quotes\"\" for ");
                sb.Append(i);
                sb.Append('"');
            }
            else
            {
                sb.Append("Plain description ");
                sb.Append(i);
            }

            sb.Append(',');
            sb.Append(string.Create(CultureInfo.InvariantCulture, $"{(i * 1.25):F2}"));
            sb.Append(i % 2 == 0 ? ",true\r\n" : ",false\r\n");
        }

        return sb.ToString();
    }
}
