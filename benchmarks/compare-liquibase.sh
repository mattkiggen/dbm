#!/usr/bin/env bash
set -euo pipefail

TARGET="postgres"
DBM_BIN=""
LB_BIN=""
PG_PORT="${DBM_PG_PORT:-5432}"
PG_HOST="${DBM_PG_HOST:-localhost}"
PG_USER="${DBM_PG_USER:-dbm}"
PG_PASS="${DBM_PG_PASSWORD:-dbm}"

for arg in "$@"; do
  case "$arg" in
    --target=*) TARGET="${arg#--target=}" ;;
    --target) shift_next="target" ;;
    --dbm=*) DBM_BIN="${arg#--dbm=}" ;;
    --liquibase=*) LB_BIN="${arg#--liquibase=}" ;;
    --port=*) PG_PORT="${arg#--port=}" ;;
    -h|--help)
      echo "Usage: $0 [--target=postgres|sqlite] [--dbm=/path/to/dbm] [--liquibase=/path/to/liquibase] [--port=5432]"
      exit 0
      ;;
    *)
      echo "Unknown option: $arg" >&2
      exit 1
      ;;
  esac
done

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
REPO_ROOT="$(cd "$SCRIPT_DIR/.." && pwd)"

if [[ -z "$DBM_BIN" ]]; then
  if [[ -x "$REPO_ROOT/artifacts/aot/dbm" ]]; then
    DBM_BIN="$REPO_ROOT/artifacts/aot/dbm"
  elif command -v dbm >/dev/null 2>&1; then
    DBM_BIN="$(command -v dbm)"
  else
    echo "Error: dbm binary not found. Run 'just publish' or pass --dbm=<path>." >&2
    exit 1
  fi
fi

if [[ -z "$LB_BIN" ]]; then
  if command -v liquibase >/dev/null 2>&1; then
    LB_BIN="$(command -v liquibase)"
  else
    echo "Error: liquibase not found on PATH. Pass --liquibase=<path>." >&2
    exit 1
  fi
elif [[ ! -x "$LB_BIN" ]]; then
  echo "Error: liquibase binary '$LB_BIN' is not executable." >&2
  exit 1
fi

LB_VERSION_LABEL="$("$LB_BIN" --version 2>/dev/null | sed -n 's/^Liquibase Version: //p' | head -n 1)"
if [[ -z "$LB_VERSION_LABEL" ]]; then
  LB_VERSION_LABEL="unknown"
fi

TMPDIR_WORK="$(mktemp -d)"
trap 'rm -rf "$TMPDIR_WORK"' EXIT

# Generate identical Liquibase-compatible XML changelogs + 10k CSV
python3 - "$TMPDIR_WORK" <<'PY'
import sys, pathlib

out = pathlib.Path(sys.argv[1])

HEADER = """<?xml version="1.0" encoding="UTF-8"?>
<databaseChangeLog
    xmlns="http://www.liquibase.org/xml/ns/dbchangelog"
    xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance"
    xsi:schemaLocation="http://www.liquibase.org/xml/ns/dbchangelog
        http://www.liquibase.org/xml/ns/dbchangelog/dbchangelog-latest.xsd">
"""
FOOTER = "</databaseChangeLog>\n"

def gen_changesets(count: int, path: pathlib.Path) -> None:
    lines = [HEADER]
    # Group in sets of 4: createTable, addColumn, createIndex, insert
    idx = 0
    tbl_num = 0
    while idx < count:
        tbl_num += 1
        t = f"bench_t{tbl_num}"
        idx += 1
        lines.append(f"""
    <changeSet id="{idx}" author="bench">
        <createTable tableName="{t}">
            <column name="id" type="INT">
                <constraints primaryKey="true" nullable="false"/>
            </column>
            <column name="name" type="VARCHAR(100)">
                <constraints nullable="false"/>
            </column>
        </createTable>
    </changeSet>""")
        if idx >= count:
            break

        idx += 1
        lines.append(f"""
    <changeSet id="{idx}" author="bench">
        <addColumn tableName="{t}">
            <column name="status" type="VARCHAR(32)" defaultValue="active"/>
        </addColumn>
        <rollback>
            <dropColumn tableName="{t}" columnName="status"/>
        </rollback>
    </changeSet>""")
        if idx >= count:
            break

        idx += 1
        lines.append(f"""
    <changeSet id="{idx}" author="bench">
        <createIndex tableName="{t}" indexName="idx_{t}_name">
            <column name="name"/>
        </createIndex>
    </changeSet>""")
        if idx >= count:
            break

        idx += 1
        lines.append(f"""
    <changeSet id="{idx}" author="bench">
        <insert tableName="{t}">
            <column name="id" valueNumeric="1"/>
            <column name="name" value="item-{tbl_num}"/>
        </insert>
        <rollback>
            <delete tableName="{t}">
                <where>id = 1</where>
            </delete>
        </rollback>
    </changeSet>""")
    lines.append(FOOTER)
    path.write_text("\n".join(lines), encoding="utf-8")

gen_changesets(10, out / "changelog-10.xml")
gen_changesets(200, out / "changelog-200.xml")

# 10,000-row CSV loadData changelog
csv_lines = ["id,code,name,amount,active"]
for i in range(1, 10001):
    active = "true" if i % 2 == 0 else "false"
    csv_lines.append(f"{i},C{i:05d},Item {i},{(i % 1000) + 0.25:.2f},{active}")
(out / "data-10k.csv").write_text("\n".join(csv_lines) + "\n", encoding="utf-8")

load_xml = f"""{HEADER}
    <changeSet id="ld-1" author="bench">
        <createTable tableName="load_bench">
            <column name="id" type="INT">
                <constraints primaryKey="true" nullable="false"/>
            </column>
            <column name="code" type="VARCHAR(16)">
                <constraints nullable="false"/>
            </column>
            <column name="name" type="VARCHAR(100)">
                <constraints nullable="false"/>
            </column>
            <column name="amount" type="DECIMAL(10,2)"/>
            <column name="active" type="BOOLEAN"/>
        </createTable>
    </changeSet>
    <changeSet id="ld-2" author="bench">
        <loadData tableName="load_bench" file="data-10k.csv" relativeToChangelogFile="true">
            <column name="id" type="NUMERIC"/>
            <column name="code" type="STRING"/>
            <column name="name" type="STRING"/>
            <column name="amount" type="NUMERIC"/>
            <column name="active" type="BOOLEAN"/>
        </loadData>
    </changeSet>
{FOOTER}"""
(out / "changelog-loaddata.xml").write_text(load_xml, encoding="utf-8")
PY

time_ms() {
  python3 - "$@" <<'PY'
import subprocess, sys, time
cmd = sys.argv[1:]
t0 = time.perf_counter()
proc = subprocess.run(cmd, stdout=subprocess.DEVNULL, stderr=subprocess.PIPE, text=True)
dt_ms = (time.perf_counter() - t0) * 1000.0
if proc.returncode != 0:
    sys.stderr.write(f"FAILED ({proc.returncode}): {' '.join(cmd)}\n{proc.stderr}\n")
    sys.exit(proc.returncode)
print(f"{dt_ms:.1f}")
PY
}

avg_time_ms() {
  local runs="$1"
  shift
  python3 - "$runs" "$@" <<'PY'
import subprocess, sys, time
runs = int(sys.argv[1])
cmd = sys.argv[2:]
# 1 warmup
subprocess.run(cmd, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL, check=True)
times = []
for _ in range(runs):
    t0 = time.perf_counter()
    proc = subprocess.run(cmd, stdout=subprocess.DEVNULL, stderr=subprocess.PIPE, text=True)
    dt_ms = (time.perf_counter() - t0) * 1000.0
    if proc.returncode != 0:
        sys.stderr.write(f"FAILED ({proc.returncode}): {' '.join(cmd)}\n{proc.stderr}\n")
        sys.exit(proc.returncode)
    times.append(dt_ms)
times.sort()
print(f"{times[len(times)//2]:.1f}")
PY
}

speedup_str() {
  if [[ "$1" == "N/A" || "$2" == "N/A" ]]; then
    echo "N/A"
    return
  fi
  python3 - "$1" "$2" <<'PY'
import sys
lb = float(sys.argv[1])
ds = float(sys.argv[2])
if ds <= 0:
    print("N/A")
else:
    print(f"{lb / ds:.1f}x")
PY
}

query_scalar_pg() {
  local db="$1"
  local sql="$2"
  docker compose -f "$REPO_ROOT/docker-compose.yml" exec -T postgres \
    psql -U "$PG_USER" -d "$db" -tAc "$sql"
}

reset_pg() {
  local db="$1"
  docker compose -f "$REPO_ROOT/docker-compose.yml" exec -T postgres \
    psql -U "$PG_USER" -d "$db" -q -c "DROP SCHEMA IF EXISTS public CASCADE; CREATE SCHEMA public;"
}

query_scalar_sqlite() {
  local dbfile="$1"
  local sql="$2"
  sqlite3 "$dbfile" "$sql"
}

if [[ "$TARGET" == "postgres" ]]; then
  LB_URL="jdbc:postgresql://${PG_HOST}:${PG_PORT}/liquibase_bench"
  DS_URL="jdbc:postgresql://${PG_HOST}:${PG_PORT}/dbm_bench"
  AUTH_ARGS=(--username="$PG_USER" --password="$PG_PASS")
  LABEL="PostgreSQL 17 (localhost:${PG_PORT})"
elif [[ "$TARGET" == "sqlite" ]]; then
  LB_DB10="$TMPDIR_WORK/lb-10.db"
  DS_DB10="$TMPDIR_WORK/ds-10.db"
  LB_DB200="$TMPDIR_WORK/lb-200.db"
  DS_DB200="$TMPDIR_WORK/ds-200.db"
  LB_DBLD="$TMPDIR_WORK/lb-ld.db"
  DS_DBLD="$TMPDIR_WORK/ds-ld.db"
  LB_URL="jdbc:sqlite:${LB_DB200}"
  DS_URL="jdbc:sqlite:${DS_DB200}"
  AUTH_ARGS=()
  LABEL="SQLite (local file)"
else
  echo "Invalid --target '$TARGET'. Use 'postgres' or 'sqlite'." >&2
  exit 1
fi

echo "Running head-to-head benchmark: Liquibase vs Dbm AOT"
echo "Target:    $LABEL"
echo "Dbm: $DBM_BIN"
echo "Liquibase: $LB_BIN ($LB_VERSION_LABEL)"
echo ""

# 1. --version (median of 3 warm runs)
LB_VER=$(avg_time_ms 3 "$LB_BIN" --version)
DS_VER=$(avg_time_ms 3 "$DBM_BIN" --version)

# 2. update (10 changesets)
if [[ "$TARGET" == "postgres" ]]; then
  reset_pg liquibase_bench
  reset_pg dbm_bench
  LB_U10_URL="$LB_URL"; DS_U10_URL="$DS_URL"
else
  LB_U10_URL="jdbc:sqlite:${LB_DB10}"; DS_U10_URL="jdbc:sqlite:${DS_DB10}"
fi
LB_U10=$(time_ms "$LB_BIN" --url="$LB_U10_URL" ${AUTH_ARGS[@]+"${AUTH_ARGS[@]}"} --search-path="$TMPDIR_WORK" --changelog-file="changelog-10.xml" update)
DS_U10=$(time_ms "$DBM_BIN" --url="$DS_U10_URL" ${AUTH_ARGS[@]+"${AUTH_ARGS[@]}"} --search-path="$TMPDIR_WORK" --changelog-file="changelog-10.xml" update)

# 3. update (200 changesets)
if [[ "$TARGET" == "postgres" ]]; then
  reset_pg liquibase_bench
  reset_pg dbm_bench
  LB_U200_URL="$LB_URL"; DS_U200_URL="$DS_URL"
else
  LB_U200_URL="jdbc:sqlite:${LB_DB200}"; DS_U200_URL="jdbc:sqlite:${DS_DB200}"
fi
LB_U200=$(time_ms "$LB_BIN" --url="$LB_U200_URL" ${AUTH_ARGS[@]+"${AUTH_ARGS[@]}"} --search-path="$TMPDIR_WORK" --changelog-file="changelog-200.xml" update)
DS_U200=$(time_ms "$DBM_BIN" --url="$DS_U200_URL" ${AUTH_ARGS[@]+"${AUTH_ARGS[@]}"} --search-path="$TMPDIR_WORK" --changelog-file="changelog-200.xml" update)

# Verify identical DATABASECHANGELOG row counts after 200 changesets
if [[ "$TARGET" == "postgres" ]]; then
  LB_C200="$(query_scalar_pg liquibase_bench 'SELECT COUNT(*) FROM databasechangelog;')"
  DS_C200="$(query_scalar_pg dbm_bench 'SELECT COUNT(*) FROM databasechangelog;')"
else
  LB_C200="$(query_scalar_sqlite "$LB_DB200" 'SELECT COUNT(*) FROM DATABASECHANGELOG;')"
  DS_C200="$(query_scalar_sqlite "$DS_DB200" 'SELECT COUNT(*) FROM DATABASECHANGELOG;')"
fi

# 4. status (after 200 changesets)
LB_STATUS=$(time_ms "$LB_BIN" --url="$LB_U200_URL" ${AUTH_ARGS[@]+"${AUTH_ARGS[@]}"} --search-path="$TMPDIR_WORK" --changelog-file="changelog-200.xml" status)
DS_STATUS=$(time_ms "$DBM_BIN" --url="$DS_U200_URL" ${AUTH_ARGS[@]+"${AUTH_ARGS[@]}"} --search-path="$TMPDIR_WORK" --changelog-file="changelog-200.xml" status)

# 5. history (after 200 changesets)
LB_HIST=$(time_ms "$LB_BIN" --url="$LB_U200_URL" ${AUTH_ARGS[@]+"${AUTH_ARGS[@]}"} history)
DS_HIST=$(time_ms "$DBM_BIN" --url="$DS_U200_URL" ${AUTH_ARGS[@]+"${AUTH_ARGS[@]}"} history)

# 6. rollback-count (50 changesets)
LB_RB=$(time_ms "$LB_BIN" --url="$LB_U200_URL" ${AUTH_ARGS[@]+"${AUTH_ARGS[@]}"} --search-path="$TMPDIR_WORK" --changelog-file="changelog-200.xml" rollback-count --count=50)
DS_RB=$(time_ms "$DBM_BIN" --url="$DS_U200_URL" ${AUTH_ARGS[@]+"${AUTH_ARGS[@]}"} --search-path="$TMPDIR_WORK" --changelog-file="changelog-200.xml" rollback-count --count=50)

# 7. update-sql (200 changesets dry-run on fresh DB)
if [[ "$TARGET" == "postgres" ]]; then
  reset_pg liquibase_bench
  reset_pg dbm_bench
else
  LB_USQL_URL="jdbc:sqlite:${TMPDIR_WORK}/lb-sql.db"
  DS_USQL_URL="jdbc:sqlite:${TMPDIR_WORK}/ds-sql.db"
  LB_U200_URL="$LB_USQL_URL"; DS_U200_URL="$DS_USQL_URL"
fi
LB_SQL=$(time_ms "$LB_BIN" --url="$LB_U200_URL" ${AUTH_ARGS[@]+"${AUTH_ARGS[@]}"} --search-path="$TMPDIR_WORK" --changelog-file="changelog-200.xml" update-sql 2>/dev/null || echo "N/A")
DS_SQL=$(time_ms "$DBM_BIN" --url="$DS_U200_URL" ${AUTH_ARGS[@]+"${AUTH_ARGS[@]}"} --search-path="$TMPDIR_WORK" --changelog-file="changelog-200.xml" update-sql)

# 8. loadData (10,000 CSV rows)
if [[ "$TARGET" == "postgres" ]]; then
  reset_pg liquibase_bench
  reset_pg dbm_bench
  LB_LD_URL="$LB_URL"; DS_LD_URL="$DS_URL"
else
  LB_LD_URL="jdbc:sqlite:${LB_DBLD}"; DS_LD_URL="jdbc:sqlite:${DS_DBLD}"
fi
LB_LD=$(time_ms "$LB_BIN" --url="$LB_LD_URL" ${AUTH_ARGS[@]+"${AUTH_ARGS[@]}"} --search-path="$TMPDIR_WORK" --changelog-file="changelog-loaddata.xml" update)
DS_LD=$(time_ms "$DBM_BIN" --url="$DS_LD_URL" ${AUTH_ARGS[@]+"${AUTH_ARGS[@]}"} --search-path="$TMPDIR_WORK" --changelog-file="changelog-loaddata.xml" update)

if [[ "$TARGET" == "postgres" ]]; then
  LB_LDR="$(query_scalar_pg liquibase_bench 'SELECT COUNT(*) FROM load_bench;')"
  DS_LDR="$(query_scalar_pg dbm_bench 'SELECT COUNT(*) FROM load_bench;')"
else
  LB_LDR="$(query_scalar_sqlite "$LB_DBLD" 'SELECT COUNT(*) FROM load_bench;')"
  DS_LDR="$(query_scalar_sqlite "$DS_DBLD" 'SELECT COUNT(*) FROM load_bench;')"
fi

echo "| Workload | Liquibase $LB_VERSION_LABEL (ms) | Dbm AOT (ms) | Speedup |"
echo "|---|---:|---:|---:|"
printf "| \`--version\` (warm median) | %s | %s | **%s** |\n" "$LB_VER" "$DS_VER" "$(speedup_str "$LB_VER" "$DS_VER")"
printf "| \`update\` (10 changesets) | %s | %s | **%s** |\n" "$LB_U10" "$DS_U10" "$(speedup_str "$LB_U10" "$DS_U10")"
printf "| \`update\` (200 changesets) | %s | %s | **%s** |\n" "$LB_U200" "$DS_U200" "$(speedup_str "$LB_U200" "$DS_U200")"
printf "| \`status\` (200 changesets) | %s | %s | **%s** |\n" "$LB_STATUS" "$DS_STATUS" "$(speedup_str "$LB_STATUS" "$DS_STATUS")"
printf "| \`history\` (200 rows) | %s | %s | **%s** |\n" "$LB_HIST" "$DS_HIST" "$(speedup_str "$LB_HIST" "$DS_HIST")"
printf "| \`rollback-count\` (50 changesets) | %s | %s | **%s** |\n" "$LB_RB" "$DS_RB" "$(speedup_str "$LB_RB" "$DS_RB")"
printf "| \`update-sql\` (200 changesets) | %s | %s | **%s** |\n" "$LB_SQL" "$DS_SQL" "$(speedup_str "$LB_SQL" "$DS_SQL")"
printf "| \`loadData\` (10,000 CSV rows) | %s | %s | **%s** |\n" "$LB_LD" "$DS_LD" "$(speedup_str "$LB_LD" "$DS_LD")"
echo ""
echo "Parity check: DATABASECHANGELOG rows (200 cs) — Liquibase=$LB_C200, Dbm=$DS_C200"
echo "Parity check: load_bench rows (10k CSV)      — Liquibase=$LB_LDR, Dbm=$DS_LDR"

if [[ "$LB_C200" != "$DS_C200" || "$LB_LDR" != "$DS_LDR" ]]; then
  echo "WARNING: Row count mismatch detected!" >&2
  exit 2
fi
