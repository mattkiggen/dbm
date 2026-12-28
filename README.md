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
dotnet restore DotSchema.sln
dotnet build DotSchema.sln -c Release

# Run all unit & integration tests
dotnet test DotSchema.sln -c Release

# Publish standalone Native AOT binary (macOS arm64 example; use linux-x64 / win-x64 as needed)
dotnet publish src/DotSchema.Cli/DotSchema.Cli.csproj -c Release -r osx-arm64 -o artifacts/aot
```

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
