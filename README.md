# dbm

**Fast, friendly, drop-in database migrations — no JVM required.**

`dbm` is a **.NET 11 Native AOT** alternative to Liquibase built for **1:1 feature parity**. It compiles to a single native binary that starts in ~6 ms, speaks your existing Liquibase changelogs and `DATABASECHANGELOG` tables, and runs **18x–117x faster** than Liquibase in real PostgreSQL and SQLite benchmarks.

---

## Why `dbm`?

- **Drop-in Liquibase compatibility:** Keep your existing XML, YAML, JSON, and Formatted SQL changelogs, `liquibase.properties`, `jdbc:` URLs, `DATABASECHANGELOG` / `DATABASECHANGELOGLOCK` tables, and Liquibase v9 (`9:<md5>`) checksums.
- **Instant startup, blazing throughput:** Zero JVM boot, zero reflection, zero GC sprawl. Runs savepoint-coalesced migrations, chunked multi-row `loadData` inserts, and native `ON CONFLICT` / `ON DUPLICATE KEY UPDATE` upserts.
- **All-in-one binary:** Ships as a self-contained Native AOT executable (`~20 MB` on macOS arm64) with live drivers for SQLite, PostgreSQL / CockroachDB, and MySQL / MariaDB — plus offline SQL generation for 16 dialects.
- **Friendly CLI:** Supports both `--kebab-case` and `--camelCase` flags and command aliases, clean human-readable tables, and zero-reflection `--format=json` output for CI/CD.

---

## Quick Start

### 1. Install

Requires the **.NET 11 SDK** (`net11.0`). With [`just`](https://github.com/casey/just) installed:

```bash
just install
```

This builds the Native AOT binary for your platform, installs it (alongside its companion native SQLite library) into `~/.local/share/dbm`, and symlinks `~/.local/bin/dbm`.

Prefer doing it manually?

```bash
dotnet publish src/Dbm.Cli/Dbm.Cli.csproj -c Release -r osx-arm64 -o artifacts/aot
# (use linux-x64, linux-arm64, or win-x64 for other platforms)
```

Custom install prefix or target RID:

```bash
PREFIX=/usr/local just install
just rid=linux-x64 publish
```

Uninstall cleanly anytime:

```bash
just uninstall
```

### 2. Try it in 30 seconds

```bash
mkdir dbm-demo && cd dbm-demo

dbm init project                                      # creates dbm.properties & changelog.xml
dbm update --url="jdbc:sqlite:demo.db"                # apply migrations
dbm status --url="jdbc:sqlite:demo.db" --verbose      # check pending changesets
dbm history --url="jdbc:sqlite:demo.db"               # inspect deployment history
dbm rollback-count --url="jdbc:sqlite:demo.db" --count=1
```

---

## Benchmarks: `dbm` vs Liquibase 4.33.0

Measured head-to-head on Apple Silicon (`macOS arm64`, .NET 11.0.0 Native AOT vs Liquibase 4.33.0 on Java 27) using [benchmarks/compare-liquibase.sh](benchmarks/compare-liquibase.sh). Every migration and bulk load was parity-checked for identical row counts (`DATABASECHANGELOG`: `200` vs `200`, `load_bench`: `10,000` vs `10,000`).

### PostgreSQL 17 (`just compare-postgres`)

| Workload | Liquibase 4.33.0 (ms) | `dbm` AOT (ms) | Speedup |
|---|---:|---:|---:|
| `--version` (warm median) | 425.3 | **6.4** | **66.5x** |
| `update` (10 changesets) | 1,515.1 | **48.4** | **31.3x** |
| `update` (200 changesets) | 2,200.2 | **94.9** | **23.2x** |
| `status` (200 changesets) | 1,545.2 | **27.7** | **55.8x** |
| `history` (200 rows) | 1,364.8 | **25.3** | **53.9x** |
| `rollback-count` (50 changesets) | 1,695.9 | **94.1** | **18.0x** |
| `update-sql` (200 changesets) | 1,701.9 | **31.1** | **54.7x** |
| `loadData` (10,000 CSV rows) | 1,898.6 | **69.6** | **27.3x** |

### SQLite (`just compare-sqlite`)

| Workload | Liquibase 4.33.0 (ms) | `dbm` AOT (ms) | Speedup |
|---|---:|---:|---:|
| `--version` (warm median) | 420.1 | **6.1** | **68.9x** |
| `update` (10 changesets) | 1,549.4 | **18.5** | **83.8x** |
| `update` (200 changesets) | 2,583.4 | **24.5** | **105.4x** |
| `status` (200 changesets) | 1,746.9 | **14.9** | **117.2x** |
| `history` (200 rows) | 1,407.7 | **15.7** | **89.7x** |
| `rollback-count` (50 changesets) | 2,069.0 | **24.0** | **86.2x** |
| `update-sql` (200 changesets) | N/A\* | **16.8** | N/A |
| `loadData` (10,000 CSV rows) | 1,634.0 | **22.0** | **74.3x** |

*\*Liquibase 4.33.0 errored on SQLite `update-sql` (`AddColumnStatement requires access to up to date database metadata`).*

Run the comparisons or micro-benchmarks yourself:

```bash
just db-up              # start local PostgreSQL 17 via docker-compose.yml
just compare-postgres   # head-to-head vs Liquibase on PostgreSQL 17
just compare-sqlite     # head-to-head vs Liquibase on SQLite
just bench              # internal micro-benchmark suite (benchmarks/Dbm.Benchmarks)
```

---

## Everyday Usage

```bash
# Preview SQL without touching the database
dbm update-sql --url="jdbc:postgresql://localhost:5432/dbm" --username=dbm --password=dbm --changelog-file=changelog.xml

# Apply migrations with contexts, labels, and changelog properties
dbm update \
  --url="jdbc:sqlite:app.db" \
  --changelog-file=changelog.xml \
  --contexts="dev" \
  --label-filter="v1.0 and !legacy" \
  -Dtable_prefix=app_

# Check status and history as JSON
dbm status --url="jdbc:sqlite:app.db" --changelog-file=changelog.xml --format=json
dbm history --url="jdbc:sqlite:app.db" --format=json

# Tag and roll back
dbm tag --url="jdbc:sqlite:app.db" --tag=v1.0
dbm rollback --url="jdbc:sqlite:app.db" --changelog-file=changelog.xml --tag=v1.0
dbm rollback-count --url="jdbc:sqlite:app.db" --changelog-file=changelog.xml --count=1

# Snapshot, diff, and export a changelog
dbm snapshot --url="jdbc:sqlite:app.db" --format=json
dbm diff --url="jdbc:sqlite:target.db" --reference-url="jdbc:sqlite:ref.db"
dbm generate-changelog --url="jdbc:sqlite:app.db" --changelog-file=exported.yaml

# Convert between XML, YAML, JSON, and Formatted SQL
dbm convert-changelog --changelog-file=changelog.xml --output-file=changelog.yaml

# Generate SQL offline without a live database
dbm update-sql --url="offline:postgresql?changeLogFile=history.csv" --changelog-file=changelog.xml

# Policy checks, HTML docs, and flow pipelines
dbm checks --changelog-file=changelog.xml
dbm db-doc --url="jdbc:sqlite:app.db" --changelog-file=changelog.xml --output-directory=docs/
dbm flow --flow-file=dbm.flowfile.yaml
```

---

## Configuration

`dbm` resolves settings in the exact order you'd expect:

1. **CLI flags** — both `--kebab-case` and `--camelCase` (e.g. `--changelog-file` / `--changeLogFile`, `-Dkey=value`)
2. **Environment variables** — `DBM_*` or `LIQUIBASE_*`
3. **Properties file** — `--defaults-file`, `dbm.properties`, or `liquibase.properties`
4. **Built-in defaults**

Both JDBC URLs (`jdbc:sqlite:...`, `jdbc:postgresql://...`, `jdbc:mysql://...`) and native .NET connection strings are supported.

---

## Feature Parity Overview

- **4 Changelog Formats (parse, serialize & convert):** XML, YAML (zero-reflection YAML 1.2 subset), JSON, and Formatted SQL — plus recursive `include` / `includeAll` with cycle detection, property substitution, and context/label inheritance.
- **16 SQL Dialects:** `sqlite`, `postgresql` (`postgres`), `mysql`, `mariadb`, `mssql` (`sqlserver`), `oracle`, `h2`, `hsqldb`, `derby`, `cockroachdb`, `db2`, `informix`, `firebird`, `sybase`, `snowflake`, `duckdb`.
- **Drivers:** Live Native AOT drivers for **SQLite** (`Microsoft.Data.Sqlite`), **PostgreSQL / CockroachDB** (`Npgsql`), and **MySQL / MariaDB** (`MySqlConnector`), plus a CSV-backed **`offline:<dbms>`** driver.
- **~45 CLI Commands:** Full `update*`, `rollback*`, `future-rollback*`, `status`, `unexpected-changesets`, `validate`, `history`, `changelog-sync*`, `mark-next-changeset-ran*`, `calculate-checksum`, `clear-checksums`, `tag`, `tag-exists`, `list-locks`, `release-locks`, `snapshot*`, `diff*`, `generate-changelog`, `convert-changelog`, `drop-all`, `execute-sql`, `db-doc`, `checks*`, `flow*`, `init project`, `help`, and `version`.
- **Safety & Governance:** Exact 14-column `DATABASECHANGELOG` & 4-column `DATABASECHANGELOGLOCK`, deterministic v9 checksums, `validCheckSum`, `runOnChange`, `runAlways`, `runOrder`, `modifySql` (forward & rollback), boolean context/label expressions, 14 built-in policy checks, static HTML docs, and YAML flow pipelines.

<details>
<summary><strong>All 57 Change Types</strong></summary>

- **Tables:** `createTable`, `dropTable`, `renameTable`, `setTableRemarks`
- **Columns:** `addColumn`, `dropColumn`, `renameColumn`, `modifyDataType`, `addAutoIncrement`, `addDefaultValue`, `dropDefaultValue`, `addNotNullConstraint`, `dropNotNullConstraint`, `setColumnRemarks`, `mergeColumns`
- **Constraints:** `addPrimaryKey`, `dropPrimaryKey`, `addForeignKeyConstraint`, `dropForeignKeyConstraint`, `dropAllForeignKeyConstraints`, `addUniqueConstraint`, `dropUniqueConstraint`, `addCheckConstraint`, `dropCheckConstraint`
- **Indexes, Views & Sequences:** `createIndex`, `dropIndex`, `createView`, `dropView`, `renameView`, `createSequence`, `dropSequence`, `alterSequence`, `renameSequence`
- **Stored Logic:** `createProcedure`, `dropProcedure`, `createTrigger`, `dropTrigger`, `createFunction`, `dropFunction`, `createPackage`, `createPackageBody`, `dropPackage`, `dropPackageBody`
- **Data / DML:** `insert`, `update`, `delete`, `loadData`, `loadUpdateData` (RFC 4180 CSV)
- **Raw SQL & Utilities:** `sql`, `sqlFile`, `empty`, `stop`, `output`, `tagDatabase`, `executeCommand`, `customChange`, `addLookupTable`

</details>

<details>
<summary><strong>All 20 Precondition Types</strong></summary>

`and`, `or`, `not`, `dbms`, `runningAs`, `changeSetExecuted`, `changeLogPropertyDefined`, `tableExists`, `columnExists`, `indexExists`, `viewExists`, `foreignKeyConstraintExists`, `primaryKeyExists`, `uniqueConstraintExists`, `sequenceExists`, `rowCount`, `tableIsEmpty`, `sqlCheck`, `expectedQuotingStrategy`, `customPrecondition`

Supports full `onFail`, `onError`, and `onSqlOutput` (`HALT`, `CONTINUE`, `MARK_RAN`, `WARN`, `TEST`, `FAIL`, `IGNORE`) semantics.

</details>

---

## Development & Local Testing

**Prerequisites:** [.NET 11 SDK](https://dotnet.microsoft.com/) (required), plus optional [`just`](https://github.com/casey/just) and Docker Compose (for the local PostgreSQL 17 test DB).

```bash
just                  # list every recipe in justfile
just build            # build Dbm.slnx (Release, zero warnings)
just test             # run all 291 unit & integration tests
just publish          # publish Native AOT binary to artifacts/aot
just install          # publish and install dbm into ~/.local
just reinstall        # uninstall and install fresh
just status           # inspect installed path, symlink, size, version & PATH
just uninstall        # remove ~/.local/bin/dbm and ~/.local/share/dbm

just db-up            # start dbm-postgres (localhost:5432, user/pass: dbm)
just db-psql          # open psql against the dbm database
just db-reset         # wipe the volume and restart fresh
just db-down          # stop dbm-postgres

just compare-postgres # benchmark dbm vs Liquibase on PostgreSQL 17
just compare-sqlite   # benchmark dbm vs Liquibase on SQLite
just bench            # run the micro-benchmark suite
```

Without `just`, run the standard `dotnet` commands against [Dbm.slnx](Dbm.slnx):

```bash
dotnet restore Dbm.slnx
dotnet build Dbm.slnx -c Release
dotnet test Dbm.slnx -c Release
```

### Project Layout

```text
Dbm.slnx
justfile
docker-compose.yml            # local PostgreSQL 17 test container (dbm-postgres)
benchmarks/
  Dbm.Benchmarks/             # internal micro-benchmark suite
  compare-liquibase.sh        # head-to-head comparison vs Liquibase
src/
  Dbm.Core/                   # pure BCL models, 57 changes, 20 preconditions, checksums, SQL splitter
  Dbm.Parsers/                # XML, YAML, JSON, Formatted SQL, CSV, properties, flow YAML
  Dbm.Dialects/               # 16 SQL dialects, auto-rollback, JDBC URLs, live & offline drivers
  Dbm.Engine/                 # history, locks, preconditions, executor, rollback, diff, docs, checks, flow
  Dbm.Cli/                    # Native AOT CLI binary (`dbm`)
tests/
  Dbm.Core.Tests/
  Dbm.Parsers.Tests/
  Dbm.Dialects.Tests/
  Dbm.Engine.Tests/
  Dbm.Cli.Tests/
  Dbm.IntegrationTests/
```
