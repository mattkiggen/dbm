# DotSchema

**DotSchema** is a high-performance, zero-reflection, **.NET 11 Native AOT** database schema migration tool engineered for **1:1 Liquibase feature parity** — compiling to a single self-contained native binary with instant startup and zero JVM dependency.

## Liquibase Feature Parity

- **4 Changelog Formats (Parse & Serialize + Cross-Format Conversion):**
  - **XML** (Liquibase XSD namespaces, all attributes, line diagnostics)
  - **YAML** (custom zero-reflection YAML 1.2 subset: block/flow mappings & sequences, `|`/`>` scalars with chomping, anchors/aliases, merge keys)
  - **JSON** (via `JsonDocument` / `Utf8JsonWriter`)
  - **Formatted SQL** (`--liquibase formatted sql`, `--changeset author:id`, `--comment`, `--preconditions`, `--precondition-*`, `--rollback`, `--rollback-sql-file`, `--validCheckSum`, `--ignoreLines`, `--property`, `--include`, `--logicalFilePath`)
  - Recursive `include` & `includeAll` (`relativeToChangelogFile`, `minDepth`, `maxDepth`, `endsWithFilter`, cycle detection, property substitution, context/label inheritance)
- **57 Strongly-Typed Change Types:**
  - Tables (`createTable`, `dropTable`, `renameTable`, `setTableRemarks`)
  - Columns (`addColumn`, `dropColumn`, `renameColumn`, `modifyDataType`, `addAutoIncrement`, `addDefaultValue`, `dropDefaultValue`, `addNotNullConstraint`, `dropNotNullConstraint`, `setColumnRemarks`, `mergeColumns`)
  - Constraints (`addPrimaryKey`, `dropPrimaryKey`, `addForeignKeyConstraint`, `dropForeignKeyConstraint`, `dropAllForeignKeyConstraints`, `addUniqueConstraint`, `dropUniqueConstraint`, `addCheckConstraint`, `dropCheckConstraint`)
  - Indexes, Views & Sequences (`createIndex`, `dropIndex`, `createView`, `dropView`, `renameView`, `createSequence`, `dropSequence`, `alterSequence`, `renameSequence`)
  - Stored Logic (`createProcedure`, `dropProcedure`, `createTrigger`, `dropTrigger`, `createFunction`, `dropFunction`, `createPackage`, `createPackageBody`, `dropPackage`, `dropPackageBody`)
  - Data / DML (`insert`, `update`, `delete`, `loadData`, `loadUpdateData` with RFC 4180 CSV reader)
  - Raw SQL & Utilities (`sql`, `sqlFile`, `empty`, `stop`, `output`, `tagDatabase`, `executeCommand`, `customChange`, `addLookupTable`)
- **20 Precondition Types:** `and`, `or`, `not`, `dbms`, `runningAs`, `changeSetExecuted`, `changeLogPropertyDefined`, `tableExists`, `columnExists`, `indexExists`, `viewExists`, `foreignKeyConstraintExists`, `primaryKeyExists`, `uniqueConstraintExists`, `sequenceExists`, `rowCount`, `tableIsEmpty`, `sqlCheck`, `expectedQuotingStrategy`, `customPrecondition` — with full `onFail`, `onError`, and `onSqlOutput` (`HALT`, `CONTINUE`, `MARK_RAN`, `WARN`, `TEST`, `FAIL`, `IGNORE`) semantics.
- **16 SQL Dialects + Live & Offline Drivers:**
  - Dialects: `sqlite`, `postgresql` (`postgres`), `mysql`, `mariadb`, `mssql` (`sqlserver`), `oracle`, `h2`, `hsqldb`, `derby`, `cockroachdb`, `db2`, `informix`, `firebird`, `sybase`, `snowflake`, `duckdb`
  - Live Native AOT drivers: **SQLite** (`Microsoft.Data.Sqlite`), **PostgreSQL / CockroachDB** (`Npgsql`), **MySQL / MariaDB** (`MySqlConnector`)
  - **Offline driver** (`offline:<dbms>?changeLogFile=...&outputLiquibaseSql=all|data_only|none`) for CSV-backed dry-run SQL generation without a live database
  - Supports both **JDBC URLs** (`jdbc:sqlite:...`, `jdbc:postgresql://...`, `jdbc:mysql://...`) and native .NET connection strings
- **Complete Migration Engine & Enterprise Tooling:**
  - Exact Liquibase 14-column `DATABASECHANGELOG` and 4-column `DATABASECHANGELOGLOCK` tables, deterministic Liquibase v9 (`9:<md5>`) checksums, `validCheckSum`, `runOnChange`, `runAlways`, `runOrder`, `modifySql` (forward & `applyToRollback`), boolean context/label expressions, layered `${property}` substitution
  - Full rollback engine: `rollback` (to tag), `rollback-count`, `rollback-to-date`, `rollback-one-changeset`, `rollback-one-update`, `future-rollback-sql`, `future-rollback-count-sql`, `future-rollback-from-tag-sql`, `update-testing-rollback`, auto-rollback + explicit SQL/change/ref/empty rollbacks
  - Schema introspection, `snapshot`, `snapshot-reference`, `diff`, `diff-changelog`, `generate-changelog`
  - Static HTML `db-doc` generator, 14 built-in quality/policy `checks`, and Liquibase `flow` YAML runner
- **~45 CLI Commands:** Supports both `--kebab-case` and `--camelCase` Liquibase flags and command aliases, `DOTSCHEMA_*` / `LIQUIBASE_*` env vars, `dotschema.properties` / `liquibase.properties`, `-Dkey=value` properties, `--output-file`, and zero-reflection `--format=json` output.

## Solution Architecture

```text
src/
  DotSchema.Core/       Pure .NET 11 BCL models, 57 changes, 20 preconditions, expressions, checksums, SQL splitter, AOT JSON context
  DotSchema.Parsers/    XML, YAML, JSON, Formatted SQL parsers & serializers, recursive loader, CSV, properties, flow YAML
  DotSchema.Dialects/   16 SQL dialects, auto-rollback generator, JDBC URL parser, SQLite/Postgres/MySQL/Offline drivers, introspectors
  DotSchema.Engine/     Migration engine (history, locks, preconditions, executor, rollback, snapshot/diff, db-doc, checks, flow)
  DotSchema.Cli/        Native AOT CLI binary (`dotschema`)
tests/
  DotSchema.Core.Tests/
  DotSchema.Parsers.Tests/
  DotSchema.Dialects.Tests/
  DotSchema.Engine.Tests/
  DotSchema.Cli.Tests/
  DotSchema.IntegrationTests/
```

## Build, Test & Native AOT Publish

Requires **.NET 11 SDK** (`net11.0`).

```bash
# Restore and build (Release, strict AOT/trim analyzers + TreatWarningsAsErrors)
dotnet restore DotSchema.slnx
dotnet build DotSchema.slnx -c Release

# Run all unit & integration tests
dotnet test DotSchema.slnx -c Release

# Publish standalone Native AOT binary (macOS arm64 example; use linux-x64 / win-x64 as needed)
dotnet publish src/DotSchema.Cli/DotSchema.Cli.csproj -c Release -r osx-arm64 -o artifacts/aot
```

If you have [`just`](https://github.com/casey/just) installed, use the included [justfile](justfile):

```bash
just                  # list all recipes
just install          # publish Native AOT binary + native libs to ~/.local/share/dotschema and symlink in ~/.local/bin
just uninstall        # remove the symlink and installed files
just reinstall        # uninstall and install fresh
just status           # check install location, size, PATH, and version
just test             # run all unit & integration tests
just bench            # run the benchmark suite
```

Override the install prefix with `PREFIX=/custom/path just install` (or `PREFIX=/custom/path just uninstall`), and override the target RID with `just rid=linux-x64 publish`.

## Performance Benchmarks

Measured on Apple Silicon (`macOS Arm64`, 10-core, `.NET 11.0.0`, Release) using `benchmarks/DotSchema.Benchmarks` (`benchmarks/baseline.json` vs `benchmarks/after.json`):

| Benchmark | Before | After | Speedup | Throughput (After) | Alloc Reduction |
|---|---:|---:|---:|---:|---:|
| `Checksum_5000ChangeSets_Repeat` | 8.664 ms | **0.026 ms** | **337.1x** | 194.6M changesets/s | **0 B** (from 7.90 MB) |
| `Checksum_5000ChangeSets_Cold` | 10.730 ms | **7.137 ms** | **1.5x** | 700.6K changesets/s | **16.8x** (7.90 MB → 481 KB) |
| `Offline_Oracle_Update_1000ChangeSets` | 396.494 ms | **14.960 ms** | **26.5x** | 66.8K changesets/s | **103.7x** (1.18 GB → 11.7 MB) |
| `Offline_Postgres_Update_1000ChangeSets` | 354.353 ms | **14.901 ms** | **23.8x** | 67.1K changesets/s | **89.8x** (1.01 GB → 11.5 MB) |
| `Parse_Xml_2000ChangeSets` | 51.427 ms | **5.934 ms** | **8.7x** | 337.0K changesets/s | **8.0x** (25.5 MB → 3.18 MB) |
| `AotCli_SqliteUpdate_500ChangeSets` | 319.844 ms | **43.173 ms** | **7.4x** | 11.6K changesets/s | End-to-end Native AOT CLI |
| `Sqlite_Update_500ChangeSets` | 221.596 ms | **33.060 ms** | **6.7x** | 15.1K changesets/s | **2.2x** (10.2 MB → 4.63 MB) |
| `Parse_Yaml_2000ChangeSets` | 46.175 ms | **7.146 ms** | **6.5x** | 279.9K changesets/s | **9.3x** (24.7 MB → 2.65 MB) |
| `Parse_Json_2000ChangeSets` | 20.251 ms | **4.011 ms** | **5.0x** | 498.7K changesets/s | **4.4x** (11.8 MB → 2.67 MB) |
| `Parse_FormattedSql_2000ChangeSets` | 4.122 ms | **1.037 ms** | **4.0x** | 1.93M changesets/s | **5.2x** (9.27 MB → 1.77 MB) |
| `Sqlite_LoadData_10000Rows` | 39.979 ms | **13.385 ms** | **3.0x** | 747.1K rows/s | **3.5x** (35.8 MB → 10.3 MB) |
| `Sqlite_LoadUpdateData_5000Rows` | 30.492 ms | **12.095 ms** | **2.5x** | 413.4K rows/s | **3.0x** (24.8 MB → 8.33 MB) |
| `SqlSplitter_10000Statements` | 2.309 ms | **0.971 ms** | **2.4x** | 10.3M stmts/s | 1.02x (4.78 MB → 4.70 MB) |
| `CsvReader_20000Rows` | 8.132 ms | **4.506 ms** | **1.8x** | 4.44M rows/s | **2.4x** (14.8 MB → 6.27 MB) |

- **Native AOT Binary (`osx-arm64`, Speed + StripSymbols):** `20 MB` (`20,880,824` bytes) Mach-O 64-bit arm64 executable, **0 IL2xxx/IL3xxx trim/AOT warnings**, ~`5.2 ms` per `--version` process invocation (`52.279 ms` for 10 runs).
- **Reproduce:** `dotnet run -c Release --project benchmarks/DotSchema.Benchmarks -- --json benchmarks/after.json --aot-binary artifacts/aot/dotschema`

## Example CLI Usage

```bash
# Scaffold a new project
dotschema init project

# Preview SQL without touching the database
dotschema update-sql --url="jdbc:sqlite:app.db" --changelog-file=changelog.xml

# Apply migrations with contexts, labels, and changelog properties
dotschema update \
  --url="jdbc:sqlite:app.db" \
  --changelog-file=changelog.xml \
  --contexts="dev" \
  --label-filter="v1.0 and !legacy" \
  -Dtable_prefix=app_

# Check migration status and deployment history as JSON
dotschema status --url="jdbc:sqlite:app.db" --changelog-file=changelog.xml --format=json
dotschema history --url="jdbc:sqlite:app.db" --format=json

# Tag and rollback
dotschema tag --url="jdbc:sqlite:app.db" --tag=v1.0
dotschema rollback --url="jdbc:sqlite:app.db" --changelog-file=changelog.xml --tag=v1.0
dotschema rollback-count --url="jdbc:sqlite:app.db" --changelog-file=changelog.xml --count=1

# Snapshot, Diff, and Generate Changelog
dotschema snapshot --url="jdbc:sqlite:app.db" --format=json
dotschema diff --url="jdbc:sqlite:target.db" --reference-url="jdbc:sqlite:ref.db"
dotschema generate-changelog --url="jdbc:sqlite:app.db" --changelog-file=exported.yaml

# Convert between XML, YAML, JSON, and Formatted SQL
dotschema convert-changelog --changelog-file=changelog.xml --output-file=changelog.yaml

# Offline SQL generation without a live database
dotschema update-sql --url="offline:postgresql?changeLogFile=history.csv" --changelog-file=changelog.xml

# Policy checks, HTML docs, and Flow pipelines
dotschema checks --changelog-file=changelog.xml
dotschema db-doc --url="jdbc:sqlite:app.db" --changelog-file=changelog.xml --output-directory=docs/
dotschema flow --flow-file=dotschema.flowfile.yaml
```
