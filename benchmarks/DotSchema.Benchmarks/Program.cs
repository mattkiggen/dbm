using System.Diagnostics;
using System.Globalization;
using System.Text;
using DotSchema.Core.Abstractions;
using DotSchema.Core.Checksum;
using DotSchema.Core.Model;
using DotSchema.Core.Sql;
using DotSchema.Dialects;
using DotSchema.Engine;
using DotSchema.Parsers;
using DotSchema.Parsers.Formats;
using DotSchema.Parsers.Json;
using DotSchema.Parsers.Sql;
using DotSchema.Parsers.Xml;
using DotSchema.Parsers.Yaml;

namespace DotSchema.Benchmarks;

public static class Program
{
    public static async Task<int> Main(string[] args)
    {
        string? jsonOutPath = null;
        string? filter = null;
        string? aotBinaryOverride = null;

        for (var i = 0; i < args.Length; i++)
        {
            if (args[i] == "--json" && i + 1 < args.Length)
            {
                jsonOutPath = args[++i];
            }
            else if (args[i].StartsWith("--json=", StringComparison.Ordinal))
            {
                jsonOutPath = args[i]["--json=".Length..];
            }
            else if (args[i] == "--filter" && i + 1 < args.Length)
            {
                filter = args[++i];
            }
            else if (args[i].StartsWith("--filter=", StringComparison.Ordinal))
            {
                filter = args[i]["--filter=".Length..];
            }
            else if (args[i] == "--aot-binary" && i + 1 < args.Length)
            {
                aotBinaryOverride = args[++i];
            }
            else if (args[i].StartsWith("--aot-binary=", StringComparison.Ordinal))
            {
                aotBinaryOverride = args[i]["--aot-binary=".Length..];
            }
        }

        var runner = new BenchmarkSuiteRunner();
        var repoRoot = FindRepoRoot();
        var aotBinary = aotBinaryOverride ?? Path.Combine(repoRoot, "artifacts", "aot", "dotschema");
        var gitCommit = TryGetGitCommit(repoRoot);

        Console.WriteLine($"DotSchema Benchmark Suite (commit: {gitCommit ?? "unknown"})");
        Console.WriteLine($"Repo root: {repoRoot}");
        Console.WriteLine($"AOT binary: {aotBinary} (exists={File.Exists(aotBinary)})");
        if (!string.IsNullOrEmpty(filter))
        {
            Console.WriteLine($"Filter: *{filter}*");
        }

        Console.WriteLine();

        bool ShouldRun(string name) =>
            string.IsNullOrEmpty(filter) || name.Contains(filter, StringComparison.OrdinalIgnoreCase);

        var tempRoot = Path.Combine(Path.GetTempPath(), $"dotschema_bench_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);

        try
        {
            // 1. Checksums (Cold & Repeat)
            if (ShouldRun("Checksum_5000ChangeSets_Cold"))
            {
                List<ChangeSet> coldSets = [];
                runner.RunSync(
                    name: "Checksum_5000ChangeSets_Cold",
                    category: "Core.Checksum",
                    unitCount: 5000,
                    unitLabel: "changesets/s",
                    warmupIterations: 2,
                    measuredIterations: 5,
                    iterationSetup: () => coldSets = WorkloadGenerators.GenerateChangeSets(5000),
                    action: () =>
                    {
                        var totalLen = 0;
                        foreach (var cs in coldSets)
                        {
                            totalLen += CanonicalChecksumCalculator.ComputeChangeSetChecksum(cs).Length;
                        }

                        if (totalLen != 5000 * 34)
                        {
                            throw new InvalidOperationException($"Unexpected checksum total length: {totalLen}");
                        }
                    });
            }

            if (ShouldRun("Checksum_5000ChangeSets_Repeat"))
            {
                var repeatSets = WorkloadGenerators.GenerateChangeSets(5000);
                // Populate any cache before timing
                foreach (var cs in repeatSets)
                {
                    _ = CanonicalChecksumCalculator.ComputeChangeSetChecksum(cs);
                }

                runner.RunSync(
                    name: "Checksum_5000ChangeSets_Repeat",
                    category: "Core.Checksum",
                    unitCount: 5000,
                    unitLabel: "changesets/s",
                    warmupIterations: 2,
                    measuredIterations: 7,
                    iterationSetup: null,
                    action: () =>
                    {
                        var totalLen = 0;
                        foreach (var cs in repeatSets)
                        {
                            totalLen += CanonicalChecksumCalculator.ComputeChangeSetChecksum(cs).Length;
                        }

                        if (totalLen != 5000 * 34)
                        {
                            throw new InvalidOperationException($"Unexpected checksum total length: {totalLen}");
                        }
                    });
            }

            // 2. SqlSplitter (10,000 statements with quotes, --, /* */, $$ blocks)
            if (ShouldRun("SqlSplitter_10000Statements"))
            {
                var sqlScript = WorkloadGenerators.GenerateComplexSqlScript(10000);
                runner.RunSync(
                    name: "SqlSplitter_10000Statements",
                    category: "Core.SqlSplitter",
                    unitCount: 10000,
                    unitLabel: "stmts/s",
                    warmupIterations: 2,
                    measuredIterations: 5,
                    iterationSetup: null,
                    action: () =>
                    {
                        var stmts = SqlSplitter.Split(sqlScript, splitStatements: true, stripComments: true);
                        if (stmts.Count != 10000)
                        {
                            throw new InvalidOperationException($"Expected 10000 statements, got {stmts.Count}");
                        }
                    });
            }

            // 3. PropertySubstitutor (10,000 strings with child scopes)
            if (ShouldRun("PropertySubstitutor_10000Strings_WithChildScopes"))
            {
                var (rootProps, inputs) = WorkloadGenerators.GeneratePropertySubstitutionWorkload(10000);
                runner.RunSync(
                    name: "PropertySubstitutor_10000Strings_WithChildScopes",
                    category: "Core.Expressions",
                    unitCount: 10000,
                    unitLabel: "strings/s",
                    warmupIterations: 2,
                    measuredIterations: 7,
                    iterationSetup: null,
                    action: () =>
                    {
                        var totalChars = 0L;
                        var scope = rootProps;
                        for (var i = 0; i < inputs.Length; i++)
                        {
                            if (i % 200 == 0)
                            {
                                scope = rootProps.CreateChildScope();
                                scope.SetChangeLogProperty("local_tag", "scope_tag", overwriteExisting: true);
                                scope.SetChangeLogProperty("local_idx", (i / 200).ToString(CultureInfo.InvariantCulture), overwriteExisting: true);
                            }

                            var substituted = scope.Substitute(inputs[i]);
                            totalChars += substituted?.Length ?? 0;
                        }

                        if (totalChars <= 0)
                        {
                            throw new InvalidOperationException("Substitution produced empty output.");
                        }
                    });
            }

            // 4. Parsers (XML, YAML, JSON, Formatted SQL — 2,000 changesets each)
            if (ShouldRun("Parse_Xml_2000ChangeSets"))
            {
                var xml = WorkloadGenerators.GenerateXmlChangeLog(2000);
                var parser = new XmlChangeLogParser();
                runner.RunSync(
                    name: "Parse_Xml_2000ChangeSets",
                    category: "Parsers",
                    unitCount: 2000,
                    unitLabel: "changesets/s",
                    warmupIterations: 2,
                    measuredIterations: 5,
                    iterationSetup: null,
                    action: () =>
                    {
                        var cl = parser.Parse("bench_2000.xml", xml);
                        if (cl.ChangeSets.Count != 2000)
                        {
                            throw new InvalidOperationException($"Expected 2000 changesets, got {cl.ChangeSets.Count}");
                        }
                    });
            }

            if (ShouldRun("Parse_Yaml_2000ChangeSets"))
            {
                var yaml = WorkloadGenerators.GenerateYamlChangeLog(2000);
                var parser = new YamlChangeLogParser();
                runner.RunSync(
                    name: "Parse_Yaml_2000ChangeSets",
                    category: "Parsers",
                    unitCount: 2000,
                    unitLabel: "changesets/s",
                    warmupIterations: 2,
                    measuredIterations: 5,
                    iterationSetup: null,
                    action: () =>
                    {
                        var cl = parser.Parse("bench_2000.yaml", yaml);
                        if (cl.ChangeSets.Count != 2000)
                        {
                            throw new InvalidOperationException($"Expected 2000 changesets, got {cl.ChangeSets.Count}");
                        }
                    });
            }

            if (ShouldRun("Parse_Json_2000ChangeSets"))
            {
                var json = WorkloadGenerators.GenerateJsonChangeLog(2000);
                var parser = new JsonChangeLogParser();
                runner.RunSync(
                    name: "Parse_Json_2000ChangeSets",
                    category: "Parsers",
                    unitCount: 2000,
                    unitLabel: "changesets/s",
                    warmupIterations: 2,
                    measuredIterations: 5,
                    iterationSetup: null,
                    action: () =>
                    {
                        var cl = parser.Parse("bench_2000.json", json);
                        if (cl.ChangeSets.Count != 2000)
                        {
                            throw new InvalidOperationException($"Expected 2000 changesets, got {cl.ChangeSets.Count}");
                        }
                    });
            }

            if (ShouldRun("Parse_FormattedSql_2000ChangeSets"))
            {
                var sqlCl = WorkloadGenerators.GenerateFormattedSqlChangeLog(2000);
                var parser = new FormattedSqlChangeLogParser();
                runner.RunSync(
                    name: "Parse_FormattedSql_2000ChangeSets",
                    category: "Parsers",
                    unitCount: 2000,
                    unitLabel: "changesets/s",
                    warmupIterations: 2,
                    measuredIterations: 5,
                    iterationSetup: null,
                    action: () =>
                    {
                        var cl = parser.Parse("bench_2000.sql", sqlCl);
                        if (cl.ChangeSets.Count != 2000)
                        {
                            throw new InvalidOperationException($"Expected 2000 changesets, got {cl.ChangeSets.Count}");
                        }
                    });
            }

            // 5. CSV Reader (20,000 rows, 6 cols, mixed quoted/escaped, CRLF)
            if (ShouldRun("CsvReader_20000Rows"))
            {
                var csv = WorkloadGenerators.GenerateCsvContent(20000, includeComments: true);
                var reader = new Rfc4180CsvReader();
                runner.RunSync(
                    name: "CsvReader_20000Rows",
                    category: "Parsers.Csv",
                    unitCount: 20000,
                    unitLabel: "rows/s",
                    warmupIterations: 2,
                    measuredIterations: 5,
                    iterationSetup: null,
                    action: () =>
                    {
                        var data = reader.Read(csv);
                        if (data.Rows.Count != 20000 || data.Headers.Count != 6)
                        {
                            throw new InvalidOperationException($"Expected 20000x6 CSV, got {data.Rows.Count}x{data.Headers.Count}");
                        }
                    });
            }

            // 6. SQLite Update 500 ChangeSets (real temp DB on disk)
            var sqlite500XmlPath = Path.Combine(tempRoot, "sqlite_500.xml");
            if (ShouldRun("Sqlite_Update_500ChangeSets") || ShouldRun("AotCli_SqliteUpdate_500ChangeSets"))
            {
                await File.WriteAllTextAsync(sqlite500XmlPath, WorkloadGenerators.GenerateXmlChangeLog(500, forSqliteExecution: true), Encoding.UTF8).ConfigureAwait(false);
            }

            if (ShouldRun("Sqlite_Update_500ChangeSets"))
            {
                var parsers = DotSchemaParsersFactory.Create(tempRoot);
                var dialects = DotSchemaDialectsFactory.Create();
                var service = DotSchemaEngineFactory.Create(parsers, dialects);
                var dbPath = string.Empty;

                await runner.RunAsync(
                    name: "Sqlite_Update_500ChangeSets",
                    category: "Engine.Sqlite",
                    unitCount: 500,
                    unitLabel: "changesets/s",
                    warmupIterations: 1,
                    measuredIterations: 3,
                    iterationSetup: () =>
                    {
                        dbPath = Path.Combine(tempRoot, $"upd500_{Guid.NewGuid():N}.db");
                        return Task.CompletedTask;
                    },
                    action: async () =>
                    {
                        var cfg = new DotSchemaConfiguration
                        {
                            Url = $"jdbc:sqlite:{dbPath}",
                            ChangeLogFile = "sqlite_500.xml",
                            SearchPath = tempRoot
                        };
                        var res = await service.UpdateAsync(new UpdateRequest(cfg)).ConfigureAwait(false);
                        if (!res.Success || res.ExecutedChangeSets.Count != 500)
                        {
                            throw new InvalidOperationException($"Expected 500 executed changesets, got success={res.Success}, count={res.ExecutedChangeSets.Count}");
                        }
                    },
                    iterationCleanup: () =>
                    {
                        DeleteSqliteFiles(dbPath);
                        return Task.CompletedTask;
                    }).ConfigureAwait(false);
            }

            // 7. SQLite LoadData (10,000 rows) & LoadUpdateData (5,000 rows)
            if (ShouldRun("Sqlite_LoadData_10000Rows"))
            {
                var csvFile = Path.Combine(tempRoot, "load_10000.csv");
                await File.WriteAllTextAsync(csvFile, WorkloadGenerators.GenerateCsvContent(10000, includeComments: false), Encoding.UTF8).ConfigureAwait(false);

                var clPath = Path.Combine(tempRoot, "load_10000.xml");
                await File.WriteAllTextAsync(clPath, """
                    <databaseChangeLog>
                      <changeSet id="load-10k" author="bench">
                        <loadData tableName="bench_items" file="load_10000.csv" relativeToChangelogFile="true">
                          <column name="id" type="NUMERIC"/>
                          <column name="code" type="STRING"/>
                          <column name="name" type="STRING"/>
                          <column name="description" type="STRING"/>
                          <column name="amount" type="NUMERIC"/>
                          <column name="active" type="BOOLEAN"/>
                        </loadData>
                      </changeSet>
                    </databaseChangeLog>
                    """, Encoding.UTF8).ConfigureAwait(false);

                var parsers = DotSchemaParsersFactory.Create(tempRoot);
                var dialects = DotSchemaDialectsFactory.Create();
                var service = DotSchemaEngineFactory.Create(parsers, dialects);
                var dbPath = string.Empty;

                await runner.RunAsync(
                    name: "Sqlite_LoadData_10000Rows",
                    category: "Engine.LoadData",
                    unitCount: 10000,
                    unitLabel: "rows/s",
                    warmupIterations: 1,
                    measuredIterations: 3,
                    iterationSetup: async () =>
                    {
                        dbPath = Path.Combine(tempRoot, $"load10k_{Guid.NewGuid():N}.db");
                        await InitializeLoadDataTableAsync(dialects, dbPath, seedRows: 0).ConfigureAwait(false);
                    },
                    action: async () =>
                    {
                        var cfg = new DotSchemaConfiguration
                        {
                            Url = $"jdbc:sqlite:{dbPath}",
                            ChangeLogFile = "load_10000.xml",
                            SearchPath = tempRoot
                        };
                        var res = await service.UpdateAsync(new UpdateRequest(cfg)).ConfigureAwait(false);
                        if (!res.Success || res.ExecutedChangeSets.Count != 1)
                        {
                            throw new InvalidOperationException($"LoadData failed: success={res.Success}, count={res.ExecutedChangeSets.Count}");
                        }
                    },
                    iterationCleanup: () =>
                    {
                        DeleteSqliteFiles(dbPath);
                        return Task.CompletedTask;
                    }).ConfigureAwait(false);
            }

            if (ShouldRun("Sqlite_LoadUpdateData_5000Rows"))
            {
                var csvFile = Path.Combine(tempRoot, "load_upsert_5000.csv");
                await File.WriteAllTextAsync(csvFile, WorkloadGenerators.GenerateCsvContent(5000, includeComments: false), Encoding.UTF8).ConfigureAwait(false);

                var clPath = Path.Combine(tempRoot, "load_upsert_5000.xml");
                await File.WriteAllTextAsync(clPath, """
                    <databaseChangeLog>
                      <changeSet id="upsert-5k" author="bench">
                        <loadUpdateData tableName="bench_items" primaryKey="id" file="load_upsert_5000.csv" relativeToChangelogFile="true">
                          <column name="id" type="NUMERIC"/>
                          <column name="code" type="STRING"/>
                          <column name="name" type="STRING"/>
                          <column name="description" type="STRING"/>
                          <column name="amount" type="NUMERIC"/>
                          <column name="active" type="BOOLEAN"/>
                        </loadUpdateData>
                      </changeSet>
                    </databaseChangeLog>
                    """, Encoding.UTF8).ConfigureAwait(false);

                var parsers = DotSchemaParsersFactory.Create(tempRoot);
                var dialects = DotSchemaDialectsFactory.Create();
                var service = DotSchemaEngineFactory.Create(parsers, dialects);
                var dbPath = string.Empty;

                await runner.RunAsync(
                    name: "Sqlite_LoadUpdateData_5000Rows",
                    category: "Engine.LoadData",
                    unitCount: 5000,
                    unitLabel: "rows/s",
                    warmupIterations: 1,
                    measuredIterations: 3,
                    iterationSetup: async () =>
                    {
                        dbPath = Path.Combine(tempRoot, $"upsert5k_{Guid.NewGuid():N}.db");
                        // Seed 2,500 existing rows so 2,500 update + 2,500 insert
                        await InitializeLoadDataTableAsync(dialects, dbPath, seedRows: 2500).ConfigureAwait(false);
                    },
                    action: async () =>
                    {
                        var cfg = new DotSchemaConfiguration
                        {
                            Url = $"jdbc:sqlite:{dbPath}",
                            ChangeLogFile = "load_upsert_5000.xml",
                            SearchPath = tempRoot
                        };
                        var res = await service.UpdateAsync(new UpdateRequest(cfg)).ConfigureAwait(false);
                        if (!res.Success || res.ExecutedChangeSets.Count != 1)
                        {
                            throw new InvalidOperationException($"LoadUpdateData failed: success={res.Success}, count={res.ExecutedChangeSets.Count}");
                        }
                    },
                    iterationCleanup: () =>
                    {
                        DeleteSqliteFiles(dbPath);
                        return Task.CompletedTask;
                    }).ConfigureAwait(false);
            }

            // 8. Offline Update (Postgres & Oracle, 1,000 changesets each)
            var offline1000XmlPath = Path.Combine(tempRoot, "offline_1000.xml");
            if (ShouldRun("Offline_Postgres_Update_1000ChangeSets") || ShouldRun("Offline_Oracle_Update_1000ChangeSets"))
            {
                await File.WriteAllTextAsync(offline1000XmlPath, WorkloadGenerators.GenerateXmlChangeLog(1000), Encoding.UTF8).ConfigureAwait(false);
            }

            if (ShouldRun("Offline_Postgres_Update_1000ChangeSets"))
            {
                await RunOfflineBenchmarkAsync(runner, tempRoot, "postgresql", "Offline_Postgres_Update_1000ChangeSets").ConfigureAwait(false);
            }

            if (ShouldRun("Offline_Oracle_Update_1000ChangeSets"))
            {
                await RunOfflineBenchmarkAsync(runner, tempRoot, "oracle", "Offline_Oracle_Update_1000ChangeSets").ConfigureAwait(false);
            }

            // 9. QualityChecks (2,000 changesets) & Snapshot + Diff (100 SQLite tables)
            if (ShouldRun("QualityChecks_2000ChangeSets"))
            {
                var dialects = DotSchemaDialectsFactory.Create();
                var checksEngine = new QualityChecksEngine();
                var changeLog = new DatabaseChangeLog
                {
                    FilePath = "quality_2000.xml",
                    ChangeSets = WorkloadGenerators.GenerateChangeSets(2000, "quality_2000.xml")
                };

                runner.RunSync(
                    name: "QualityChecks_2000ChangeSets",
                    category: "Engine.QualityChecks",
                    unitCount: 2000,
                    unitLabel: "changesets/s",
                    warmupIterations: 2,
                    measuredIterations: 5,
                    iterationSetup: null,
                    action: () =>
                    {
                        var res = checksEngine.Run(changeLog, null, dialects.AutoRollbackGenerator, "changelog");
                        if (res.TotalChecksExecuted < 10)
                        {
                            throw new InvalidOperationException($"Expected >=10 checks executed, got {res.TotalChecksExecuted}");
                        }
                    });
            }

            if (ShouldRun("Snapshot_Diff_100Tables"))
            {
                var parsers = DotSchemaParsersFactory.Create(tempRoot);
                var dialects = DotSchemaDialectsFactory.Create();
                var service = DotSchemaEngineFactory.Create(parsers, dialects);

                var refDb = Path.Combine(tempRoot, "snap_ref_100.db");
                var tgtDb = Path.Combine(tempRoot, "snap_tgt_100.db");

                await Build100TableSqliteDbAsync(dialects, refDb, tableCount: 100, withDrift: false).ConfigureAwait(false);
                await Build100TableSqliteDbAsync(dialects, tgtDb, tableCount: 95, withDrift: true).ConfigureAwait(false);

                try
                {
                    var diffCfg = new DotSchemaConfiguration
                    {
                        Url = $"jdbc:sqlite:{tgtDb}",
                        ReferenceUrl = $"jdbc:sqlite:{refDb}"
                    };

                    await runner.RunAsync(
                        name: "Snapshot_Diff_100Tables",
                        category: "Engine.SnapshotDiff",
                        unitCount: 100,
                        unitLabel: "tables/s",
                        warmupIterations: 1,
                        measuredIterations: 5,
                        iterationSetup: null,
                        action: async () =>
                        {
                            var diff = await service.DiffAsync(new DiffRequest(diffCfg)).ConfigureAwait(false);
                            if (diff.AreEqual || diff.Changes.Count == 0)
                            {
                                throw new InvalidOperationException("Expected non-empty diff between 100-table reference and drifted target.");
                            }
                        }).ConfigureAwait(false);
                }
                finally
                {
                    DeleteSqliteFiles(refDb);
                    DeleteSqliteFiles(tgtDb);
                }
            }

            // 10. AOT CLI Subprocess benchmarks
            if (ShouldRun("AotCli_Version_Warm"))
            {
                EnsureAotBinaryExists(aotBinary);
                await runner.RunAsync(
                    name: "AotCli_Version_Warm",
                    category: "Cli.Aot",
                    unitCount: 10,
                    unitLabel: "runs/s",
                    warmupIterations: 1,
                    measuredIterations: 3,
                    iterationSetup: null,
                    action: async () =>
                    {
                        for (var r = 0; r < 10; r++)
                        {
                            var (code, stdout, stderr) = await RunProcessAsync(aotBinary, ["--version"]).ConfigureAwait(false);
                            if (code != 0 || !stdout.Contains("dotschema", StringComparison.OrdinalIgnoreCase))
                            {
                                throw new InvalidOperationException($"AOT --version failed (exit={code}): {stderr}");
                            }
                        }
                    }).ConfigureAwait(false);
            }

            if (ShouldRun("AotCli_SqliteUpdate_500ChangeSets"))
            {
                EnsureAotBinaryExists(aotBinary);
                var dbPath = string.Empty;

                await runner.RunAsync(
                    name: "AotCli_SqliteUpdate_500ChangeSets",
                    category: "Cli.Aot",
                    unitCount: 500,
                    unitLabel: "changesets/s",
                    warmupIterations: 1,
                    measuredIterations: 3,
                    iterationSetup: () =>
                    {
                        dbPath = Path.Combine(tempRoot, $"aot500_{Guid.NewGuid():N}.db");
                        return Task.CompletedTask;
                    },
                    action: async () =>
                    {
                        var (code, stdout, stderr) = await RunProcessAsync(
                            aotBinary,
                            [
                                "update",
                                $"--url=jdbc:sqlite:{dbPath}",
                                "--changelog-file=sqlite_500.xml",
                                $"--search-path={tempRoot}"
                            ]).ConfigureAwait(false);
                        if (code != 0)
                        {
                            throw new InvalidOperationException($"AOT update failed (exit={code}): {stderr}\n{stdout}");
                        }
                    },
                    iterationCleanup: () =>
                    {
                        DeleteSqliteFiles(dbPath);
                        return Task.CompletedTask;
                    }).ConfigureAwait(false);
            }

            runner.PrintSummaryTable();

            if (!string.IsNullOrEmpty(jsonOutPath))
            {
                runner.WriteJsonReport(jsonOutPath, gitCommit);
                Console.WriteLine();
                Console.WriteLine($"Saved JSON benchmark report to: {Path.GetFullPath(jsonOutPath)}");
            }

            return 0;
        }
        finally
        {
            try
            {
                if (Directory.Exists(tempRoot))
                {
                    Directory.Delete(tempRoot, recursive: true);
                }
            }
            catch
            {
                // Best-effort temp cleanup
            }
        }
    }

    private static async Task RunOfflineBenchmarkAsync(
        BenchmarkSuiteRunner runner,
        string tempRoot,
        string dbms,
        string benchmarkName)
    {
        var parsers = DotSchemaParsersFactory.Create(tempRoot);
        var dialects = DotSchemaDialectsFactory.Create();
        var service = DotSchemaEngineFactory.Create(parsers, dialects);
        var csvPath = string.Empty;

        await runner.RunAsync(
            name: benchmarkName,
            category: "Dialects.Offline",
            unitCount: 1000,
            unitLabel: "changesets/s",
            warmupIterations: 1,
            measuredIterations: 3,
            iterationSetup: () =>
            {
                csvPath = Path.Combine(tempRoot, $"offline_{dbms}_{Guid.NewGuid():N}.csv");
                return Task.CompletedTask;
            },
            action: async () =>
            {
                var cfg = new DotSchemaConfiguration
                {
                    Url = $"offline:{dbms}?changeLogFile={csvPath}&outputLiquibaseSql=all",
                    ChangeLogFile = "offline_1000.xml",
                    SearchPath = tempRoot
                };
                var res = await service.UpdateAsync(new UpdateRequest(cfg)).ConfigureAwait(false);
                if (!res.Success || res.ExecutedChangeSets.Count != 1000)
                {
                    throw new InvalidOperationException($"Offline {dbms} update failed: success={res.Success}, count={res.ExecutedChangeSets.Count}");
                }
            },
            iterationCleanup: () =>
            {
                if (!string.IsNullOrEmpty(csvPath) && File.Exists(csvPath))
                {
                    File.Delete(csvPath);
                }

                return Task.CompletedTask;
            }).ConfigureAwait(false);
    }

    private static async Task InitializeLoadDataTableAsync(DialectServices dialects, string dbPath, int seedRows)
    {
        var url = $"jdbc:sqlite:{dbPath}";
        var driver = dialects.DriverRegistry.GetDriver(url);
        await using var conn = driver.CreateConnection(url);
        await conn.OpenAsync().ConfigureAwait(false);

        await using var tx = await conn.BeginTransactionAsync().ConfigureAwait(false);
        await conn.ExecuteNonQueryAsync(
            """
            CREATE TABLE bench_items (
                id INTEGER PRIMARY KEY NOT NULL,
                code TEXT NOT NULL,
                name TEXT NOT NULL,
                description TEXT,
                amount REAL,
                active INTEGER
            );
            """,
            transaction: tx).ConfigureAwait(false);

        if (seedRows > 0)
        {
            // Seed existing rows efficiently using batched multi-row INSERTs (outside measured region)
            const int batchSize = 250;
            for (var start = 1; start <= seedRows; start += batchSize)
            {
                var end = Math.Min(seedRows, start + batchSize - 1);
                var sb = new StringBuilder();
                sb.Append("INSERT INTO bench_items (id, code, name, description, amount, active) VALUES ");
                for (var id = start; id <= end; id++)
                {
                    if (id > start)
                    {
                        sb.Append(',');
                    }

                    sb.Append(string.Create(CultureInfo.InvariantCulture, $"({id},'OLD-{id}','Old_{id}','Initial',1.00,0)"));
                }

                await conn.ExecuteNonQueryAsync(sb.ToString(), transaction: tx).ConfigureAwait(false);
            }
        }

        await tx.CommitAsync().ConfigureAwait(false);
    }

    private static async Task Build100TableSqliteDbAsync(DialectServices dialects, string dbPath, int tableCount, bool withDrift)
    {
        var url = $"jdbc:sqlite:{dbPath}";
        var driver = dialects.DriverRegistry.GetDriver(url);
        await using var conn = driver.CreateConnection(url);
        await conn.OpenAsync().ConfigureAwait(false);

        await using var tx = await conn.BeginTransactionAsync().ConfigureAwait(false);
        for (var i = 0; i < tableCount; i++)
        {
            var tableName = string.Create(CultureInfo.InvariantCulture, $"snap_tbl_{i:D3}");
            var omitExtraCol = withDrift && i < 10;
            var extraCol = omitExtraCol ? string.Empty : ", status TEXT DEFAULT 'active'";

            await conn.ExecuteNonQueryAsync(
                $"CREATE TABLE {tableName} (id INTEGER PRIMARY KEY NOT NULL, code TEXT NOT NULL UNIQUE, name TEXT, amount REAL DEFAULT 0{extraCol});",
                transaction: tx).ConfigureAwait(false);

            if (!(withDrift && i >= 10 && i < 15))
            {
                await conn.ExecuteNonQueryAsync(
                    $"CREATE INDEX idx_{tableName}_name ON {tableName} (name);",
                    transaction: tx).ConfigureAwait(false);
            }
        }

        var viewCount = withDrift ? 8 : 10;
        for (var v = 0; v < viewCount; v++)
        {
            var tableName = string.Create(CultureInfo.InvariantCulture, $"snap_tbl_{v:D3}");
            await conn.ExecuteNonQueryAsync(
                $"CREATE VIEW v_snap_{v:D2} AS SELECT id, code FROM {tableName};",
                transaction: tx).ConfigureAwait(false);
        }

        await tx.CommitAsync().ConfigureAwait(false);
    }

    private static void DeleteSqliteFiles(string dbPath)
    {
        if (string.IsNullOrEmpty(dbPath))
        {
            return;
        }

        TryDelete(dbPath);
        TryDelete(dbPath + "-wal");
        TryDelete(dbPath + "-shm");
        TryDelete(dbPath + "-journal");
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch
        {
            // Ignore cleanup race
        }
    }

    private static void EnsureAotBinaryExists(string aotBinary)
    {
        if (!File.Exists(aotBinary))
        {
            throw new FileNotFoundException($"AOT binary not found at '{aotBinary}'. Pass --aot-binary <path> or build artifacts/aot/dotschema.", aotBinary);
        }
    }

    private static async Task<(int ExitCode, string StdOut, string StdErr)> RunProcessAsync(string fileName, string[] arguments)
    {
        var psi = new ProcessStartInfo
        {
            FileName = fileName,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        foreach (var arg in arguments)
        {
            psi.ArgumentList.Add(arg);
        }

        using var proc = Process.Start(psi) ?? throw new InvalidOperationException($"Failed to start '{fileName}'.");
        var stdoutTask = proc.StandardOutput.ReadToEndAsync();
        var stderrTask = proc.StandardError.ReadToEndAsync();
        await proc.WaitForExitAsync().ConfigureAwait(false);
        return (proc.ExitCode, await stdoutTask.ConfigureAwait(false), await stderrTask.ConfigureAwait(false));
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(Directory.GetCurrentDirectory());
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "DotSchema.slnx")))
            {
                return dir.FullName;
            }

            dir = dir.Parent;
        }

        dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "DotSchema.slnx")))
            {
                return dir.FullName;
            }

            dir = dir.Parent;
        }

        return Directory.GetCurrentDirectory();
    }

    private static string? TryGetGitCommit(string repoRoot)
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = "git",
                WorkingDirectory = repoRoot,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            psi.ArgumentList.Add("rev-parse");
            psi.ArgumentList.Add("--short");
            psi.ArgumentList.Add("HEAD");
            using var proc = Process.Start(psi);
            if (proc is null)
            {
                return null;
            }

            var output = proc.StandardOutput.ReadToEnd().Trim();
            proc.WaitForExit(2000);
            return proc.ExitCode == 0 && output.Length > 0 ? output : null;
        }
        catch
        {
            return null;
        }
    }
}
