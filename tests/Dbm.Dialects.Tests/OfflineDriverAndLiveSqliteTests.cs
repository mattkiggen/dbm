using Dbm.Core.Abstractions;
using Dbm.Core.Sql;
using Dbm.Dialects.Drivers;
using Dbm.Dialects.Introspection;
using Xunit;

namespace Dbm.Dialects.Tests;

public sealed class OfflineDriverAndLiveSqliteTests
{
    [Fact]
    public async Task OfflineDriver_PersistsCsvAndCapturesSql()
    {
        var tempCsv = Path.Combine(Path.GetTempPath(), $"dbm_offline_{Guid.NewGuid():N}.csv");
        try
        {
            await using (var conn = new OfflineDatabaseConnection($"offline:postgresql?changeLogFile={tempCsv}&outputLiquibaseSql=data_only"))
            {
                await conn.OpenAsync();
                await conn.ExecuteNonQueryAsync("CREATE TABLE DATABASECHANGELOG (ID VARCHAR(255))");
                await conn.ExecuteNonQueryAsync("CREATE TABLE users (id INT PRIMARY KEY)");
                await conn.ExecuteNonQueryAsync(
                    "INSERT INTO DATABASECHANGELOG (ID, AUTHOR, FILENAME, ORDEREXECUTED, EXECTYPE, MD5SUM) VALUES (@id, @author, @filename, @order, @exec, @md5)",
                    [
                        new("id", "001"),
                        new("author", "dev"),
                        new("filename", "changelog.xml"),
                        new("order", 1),
                        new("exec", "EXECUTED"),
                        new("md5", "9:abc")
                    ]);

                Assert.Equal(2, conn.EmittedSql.Count);
                Assert.Contains("CREATE TABLE users", conn.EmittedSql[0]);
                Assert.Contains("INSERT INTO DATABASECHANGELOG", conn.EmittedSql[1]);
                Assert.False(File.Exists(tempCsv));
            }

            Assert.True(File.Exists(tempCsv));

            // Re-open from CSV and verify row persisted
            await using (var conn2 = new OfflineDatabaseConnection($"offline:postgresql?changeLogFile={tempCsv}&outputLiquibaseSql=all"))
            {
                await conn2.OpenAsync();
                var count = await conn2.ExecuteScalarAsync("SELECT COUNT(*) FROM DATABASECHANGELOG");
                Assert.Equal(1L, count);

                var rows = await conn2.ExecuteQueryAsync("SELECT * FROM DATABASECHANGELOG");
                Assert.Single(rows.Rows);
                Assert.Equal("001", rows.GetString(0, "ID"));
                Assert.Equal("dev", rows.GetString(0, "AUTHOR"));
                Assert.Equal("9:abc", rows.GetString(0, "MD5SUM"));

                await conn2.ExecuteNonQueryAsync("UPDATE DATABASECHANGELOG SET MD5SUM = NULL");
                var afterClear = await conn2.ExecuteQueryAsync("SELECT * FROM DATABASECHANGELOG");
                Assert.Null(afterClear.GetString(0, "MD5SUM"));
            }
        }
        finally
        {
            if (File.Exists(tempCsv))
            {
                File.Delete(tempCsv);
            }
        }
    }

    [Fact]
    public async Task OfflineDriver_HandlesQuotedIdentifiersInMaxUpdateAndDelete()
    {
        var tempCsv = Path.Combine(Path.GetTempPath(), $"dbm_offline_q_{Guid.NewGuid():N}.csv");
        try
        {
            await using var conn = new OfflineDatabaseConnection($"offline:postgresql?changeLogFile={tempCsv}&outputLiquibaseSql=all");
            await conn.OpenAsync();

            await conn.ExecuteNonQueryAsync("INSERT INTO \"DATABASECHANGELOG\" (\"ID\", \"AUTHOR\", \"FILENAME\", \"ORDEREXECUTED\", \"EXECTYPE\", \"MD5SUM\") VALUES ('001', 'dev', 'cl.xml', 1, 'EXECUTED', '9:aaa')");
            await conn.ExecuteNonQueryAsync("INSERT INTO \"DATABASECHANGELOG\" (\"ID\", \"AUTHOR\", \"FILENAME\", \"ORDEREXECUTED\", \"EXECTYPE\", \"MD5SUM\") VALUES ('002', 'dev', 'cl.xml', 2, 'EXECUTED', '9:bbb')");

            Assert.Equal(2, await conn.ExecuteScalarAsync("SELECT MAX(\"ORDEREXECUTED\") FROM \"DATABASECHANGELOG\""));
            Assert.Equal(2, await conn.ExecuteScalarAsync("SELECT MAX(`ORDEREXECUTED`) FROM `DATABASECHANGELOG`"));
            Assert.Equal(2, await conn.ExecuteScalarAsync("SELECT MAX([ORDEREXECUTED]) FROM [DATABASECHANGELOG]"));

            await conn.ExecuteNonQueryAsync("UPDATE \"DATABASECHANGELOG\" SET \"TAG\" = 'v1.0', \"MD5SUM\" = '9:xyz' WHERE \"ID\" = '001' AND \"AUTHOR\" = 'dev' AND \"FILENAME\" = 'cl.xml'");
            var tagged = await conn.ExecuteQueryAsync("SELECT * FROM \"DATABASECHANGELOG\"");
            Assert.Equal("v1.0", tagged.GetString(0, "TAG"));
            Assert.Equal("9:xyz", tagged.GetString(0, "MD5SUM"));
            Assert.Null(tagged.GetString(1, "TAG"));
            Assert.Equal("9:bbb", tagged.GetString(1, "MD5SUM"));

            await conn.ExecuteNonQueryAsync("UPDATE \"DATABASECHANGELOG\" SET \"MD5SUM\" = NULL");
            var cleared = await conn.ExecuteQueryAsync("SELECT * FROM \"DATABASECHANGELOG\"");
            Assert.Null(cleared.GetString(0, "MD5SUM"));
            Assert.Null(cleared.GetString(1, "MD5SUM"));

            await conn.ExecuteNonQueryAsync("DELETE FROM \"DATABASECHANGELOG\" WHERE \"ID\" = '001' AND \"AUTHOR\" = 'dev' AND \"FILENAME\" = 'cl.xml'");
            var remaining = await conn.ExecuteQueryAsync("SELECT * FROM \"DATABASECHANGELOG\"");
            Assert.Single(remaining.Rows);
            Assert.Equal("002", remaining.GetString(0, "ID"));
            await conn.ExecuteNonQueryAsync("INSERT INTO \"DATABASECHANGELOG\" (\"ID\", \"AUTHOR\", \"FILENAME\", \"DATEEXECUTED\", \"ORDEREXECUTED\", \"EXECTYPE\", \"MD5SUM\") VALUES ('003', 'dev', 'cl.xml', TO_TIMESTAMP('2026-12-28 21:25:00', 'YYYY-MM-DD HH24:MI:SS'), 3, 'EXECUTED', '9:ccc')");
            var withOraDate = await conn.ExecuteQueryAsync("SELECT * FROM \"DATABASECHANGELOG\"");
            Assert.Equal(2, withOraDate.Rows.Count);
            Assert.Equal("003", withOraDate.GetString(1, "ID"));
            Assert.Equal("3", withOraDate.GetString(1, "ORDEREXECUTED"));
            Assert.Equal("EXECUTED", withOraDate.GetString(1, "EXECTYPE"));
            Assert.Equal("9:ccc", withOraDate.GetString(1, "MD5SUM"));
        }
        finally
        {
            if (File.Exists(tempCsv))
            {
                File.Delete(tempCsv);
            }
        }
    }

    [Fact]
    public async Task LiveSqlite_TransactionsParameterizedQueriesAndFullIntrospection()
    {
        var services = DbmDialectsFactory.Create();
        var driver = services.DriverRegistry.GetDriver("jdbc:sqlite::memory:");
        await using var conn = driver.CreateConnection("jdbc:sqlite::memory:");
        await conn.OpenAsync();

        // Create schema with PK, AUTOINCREMENT, FK, UQ, CHECK, INDEX, VIEW
        await conn.ExecuteNonQueryAsync("""
            CREATE TABLE users (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                email TEXT NOT NULL UNIQUE,
                role TEXT DEFAULT 'standard',
                age INTEGER DEFAULT 18 CHECK (age >= 0)
            )
            """);
        await conn.ExecuteNonQueryAsync("""
            CREATE TABLE orders (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                user_id INTEGER NOT NULL,
                total NUMERIC(10, 2) NOT NULL,
                CONSTRAINT fk_orders_user FOREIGN KEY (user_id) REFERENCES users(id) ON DELETE CASCADE
            )
            """);
        await conn.ExecuteNonQueryAsync("CREATE INDEX idx_orders_user ON orders(user_id)");
        await conn.ExecuteNonQueryAsync("CREATE VIEW v_user_orders AS SELECT u.id, o.total FROM users u JOIN orders o ON o.user_id = u.id");

        // Transaction commit & rollback
        await using (var tx = await conn.BeginTransactionAsync())
        {
            await conn.ExecuteNonQueryAsync("INSERT INTO users (email, age) VALUES (@e, @a)", [new("e", "a@example.com"), new("a", 30)], tx);
            await tx.CommitAsync();
        }

        await using (var tx = await conn.BeginTransactionAsync())
        {
            await conn.ExecuteNonQueryAsync("INSERT INTO users (email, age) VALUES (@e, @a)", [new("e", "rollback@example.com"), new("a", 25)], tx);
            await tx.RollbackAsync();
        }

        Assert.Equal(1L, await conn.ExecuteScalarAsync("SELECT COUNT(*) FROM users"));

        // Introspect
        var introspector = services.IntrospectorRegistry.GetByDialect("sqlite");
        var snapshot = await introspector.SnapshotAsync(conn);
        Assert.Equal("sqlite", snapshot.DialectName);
        var schema = Assert.Single(snapshot.Schemas);

        var users = schema.Tables.Single(t => t.Name == "users");
        Assert.Equal(4, users.Columns.Count);
        Assert.True(users.Columns.Single(c => c.Name == "id").AutoIncrement);
        Assert.Equal("standard", users.Columns.Single(c => c.Name == "role").DefaultValue);
        Assert.Equal("18", users.Columns.Single(c => c.Name == "age").DefaultValue);
        Assert.NotNull(users.PrimaryKey);
        Assert.Single(users.UniqueConstraints);
        Assert.Single(users.CheckConstraints);
        Assert.Contains("age >= 0", users.CheckConstraints[0].Expression);

        var orders = schema.Tables.Single(t => t.Name == "orders");
        var fk = Assert.Single(orders.ForeignKeys);
        Assert.Equal("fk_orders_user", fk.Name);
        Assert.Equal("users", fk.ReferencedTableName);
        Assert.Equal("CASCADE", fk.OnDelete);
        var idx = Assert.Single(orders.Indexes);
        Assert.Equal("idx_orders_user", idx.Name);
        Assert.Equal(["user_id"], idx.ColumnNames);

        var view = Assert.Single(schema.Views);
        Assert.Equal("v_user_orders", view.Name);
        Assert.NotNull(view.Definition);
        Assert.StartsWith("SELECT", view.Definition.TrimStart(), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("CREATE VIEW", view.Definition, StringComparison.OrdinalIgnoreCase);

        // Exists helpers
        Assert.True(await introspector.TableExistsAsync(conn, null, "USERS"));
        Assert.False(await introspector.TableExistsAsync(conn, null, "missing"));
        Assert.True(await introspector.ColumnExistsAsync(conn, null, "users", "email"));
        Assert.False(await introspector.ColumnExistsAsync(conn, null, "users", "missing"));
        Assert.True(await introspector.IndexExistsAsync(conn, null, "orders", "idx_orders_user"));
        Assert.True(await introspector.IndexExistsAsync(conn, null, "orders", null, "user_id"));
        Assert.True(await introspector.ViewExistsAsync(conn, null, "v_user_orders"));
        Assert.True(await introspector.ForeignKeyExistsAsync(conn, null, "orders", "fk_orders_user"));
        Assert.True(await introspector.PrimaryKeyExistsAsync(conn, null, "users"));
        Assert.False(await introspector.SequenceExistsAsync(conn, null, "any_seq"));
    }

    [Fact]
    public async Task OfflineDriver_PersistsOnCommitAndDispose()
    {
        var tempCsv = Path.Combine(Path.GetTempPath(), $"dbm_offline_commit_{Guid.NewGuid():N}.csv");
        try
        {
            await using (var conn = new OfflineDatabaseConnection($"offline:oracle?changeLogFile={tempCsv}&outputLiquibaseSql=all"))
            {
                await conn.OpenAsync();
                await using (var tx = await conn.BeginTransactionAsync())
                {
                    await conn.ExecuteBatchNonQueryAsync(
                    [
                        new SqlStatement("INSERT INTO DATABASECHANGELOG (ID, AUTHOR, FILENAME, ORDEREXECUTED, EXECTYPE, MD5SUM) VALUES ('001', 'dev', 'cl.xml', 1, 'EXECUTED', '9:a1')"),
                        new SqlStatement("INSERT INTO DATABASECHANGELOG (ID, AUTHOR, FILENAME, ORDEREXECUTED, EXECTYPE, MD5SUM) VALUES ('002', 'dev', 'cl.xml', 2, 'EXECUTED', '9:a2')")
                    ], tx);
                    Assert.False(File.Exists(tempCsv));
                    await tx.CommitAsync();
                }

                Assert.True(File.Exists(tempCsv));
                await conn.ExecuteParameterizedBatchAsync(
                    "INSERT INTO DATABASECHANGELOG (ID, AUTHOR, FILENAME, ORDEREXECUTED, EXECTYPE, MD5SUM) VALUES (@id, @author, @filename, @order, @exec, @md5)",
                    [
                        [new("id", "003"), new("author", "dev"), new("filename", "cl.xml"), new("order", 3), new("exec", "EXECUTED"), new("md5", "9:a3")],
                        [new("id", "004"), new("author", "dev"), new("filename", "cl.xml"), new("order", 4), new("exec", "EXECUTED"), new("md5", "9:a4")]
                    ]);
            }

            await using var reopened = new OfflineDatabaseConnection($"offline:oracle?changeLogFile={tempCsv}&outputLiquibaseSql=all");
            await reopened.OpenAsync();
            Assert.Equal(4L, await reopened.ExecuteScalarAsync("SELECT COUNT(*) FROM DATABASECHANGELOG"));
            Assert.Equal(4, await reopened.ExecuteScalarAsync("SELECT MAX(ORDEREXECUTED) FROM DATABASECHANGELOG"));
            var rows = await reopened.ExecuteQueryAsync("SELECT * FROM DATABASECHANGELOG");
            Assert.Equal("001", rows.GetString(0, "ID"));
            Assert.Equal("004", rows.GetString(3, "ID"));
            Assert.Equal("9:a4", rows.GetString(3, "MD5SUM"));
        }
        finally
        {
            if (File.Exists(tempCsv))
            {
                File.Delete(tempCsv);
            }
        }
    }

    [Fact]
    public void PostgresMayContainMultipleCommands_ClassifiesStatementsAccurately()
    {
        Assert.False(PostgresDatabaseConnection.MayContainMultipleCommands(""));
        Assert.False(PostgresDatabaseConnection.MayContainMultipleCommands("CREATE TABLE t (id INT)"));
        Assert.False(PostgresDatabaseConnection.MayContainMultipleCommands("CREATE TABLE t (id INT);"));
        Assert.False(PostgresDatabaseConnection.MayContainMultipleCommands("CREATE TABLE t (id INT);  \n\t "));
        Assert.True(PostgresDatabaseConnection.MayContainMultipleCommands("CREATE TABLE a (id INT); CREATE TABLE b (id INT);"));
        Assert.True(PostgresDatabaseConnection.MayContainMultipleCommands("CREATE FUNCTION f() RETURNS INT AS $$ BEGIN RETURN 1; END; $$ LANGUAGE plpgsql;"));
        Assert.True(PostgresDatabaseConnection.MayContainMultipleCommands("SELECT 'a;b'"));
        Assert.False(PostgresDatabaseConnection.MayContainMultipleCommands("CREATE FUNCTION const_one() RETURNS INT LANGUAGE SQL BEGIN ATOMIC SELECT 1; END;"));
        Assert.False(PostgresDatabaseConnection.MayContainMultipleCommands("-- leading comment\nCREATE OR REPLACE FUNCTION const_one() RETURNS INT LANGUAGE SQL BEGIN ATOMIC SELECT 1; END"));
        Assert.True(PostgresDatabaseConnection.MayContainMultipleCommands("DROP FUNCTION IF EXISTS f(); CREATE FUNCTION f() RETURNS INT LANGUAGE SQL BEGIN ATOMIC SELECT 1; END;"));
    }

    [Fact]
    public async Task LiveSqlite_ParameterizedBatchAndFileWalMode()
    {
        var tempDb = Path.Combine(Path.GetTempPath(), $"dbm_wal_{Guid.NewGuid():N}.db");
        try
        {
            var services = DbmDialectsFactory.Create();
            var driver = services.DriverRegistry.GetDriver($"jdbc:sqlite:{tempDb}");
            await using var conn = driver.CreateConnection($"jdbc:sqlite:{tempDb}");
            await conn.OpenAsync();

            var journalMode = Convert.ToString(await conn.ExecuteScalarAsync("PRAGMA journal_mode;"));
            Assert.Equal("wal", journalMode, ignoreCase: true);

            await conn.ExecuteBatchNonQueryAsync(
            [
                new SqlStatement("CREATE TABLE items (id INTEGER PRIMARY KEY, name TEXT NOT NULL)"),
                new SqlStatement("INSERT INTO items (id, name) VALUES (1, 'seed')")
            ]);

            await using (var tx = await conn.BeginTransactionAsync())
            {
                var upsertSql = services.DialectRegistry.GetByName("sqlite").GenerateUpsertSql(
                    "items", ["id", "name"], ["id"], ["name"], ["@p0", "@p1"])!;
                await conn.ExecuteParameterizedBatchAsync(
                    upsertSql,
                    [
                        [new("p0", 1L), new("p1", "updated")],
                        [new("p0", 2L), new("p1", "second")],
                        [new("p0", 3L), new("p1", "third")]
                    ],
                    tx);
                await tx.CommitAsync();
            }

            var result = await conn.ExecuteQueryAsync("SELECT id, name FROM items ORDER BY id");
            Assert.Equal(3, result.Rows.Count);
            Assert.Equal("updated", result.GetString(0, "name"));
            Assert.Equal("second", result.GetString(1, "name"));
            Assert.Equal("third", result.GetString(2, "name"));
        }
        finally
        {
            foreach (var suffix in new[] { "", "-wal", "-shm" })
            {
                var path = tempDb + suffix;
                if (File.Exists(path))
                {
                    File.Delete(path);
                }
            }
        }
    }

    [Fact]
    public async Task PostgresIntrospector_BuildsSnapshotFromCatalogQueries()
    {
        var introspector = new PostgresSchemaIntrospector();
        var conn = new FakePostgresConnection();
        var snapshot = await introspector.SnapshotAsync(conn, "public");

        var schema = Assert.Single(snapshot.Schemas);
        var table = Assert.Single(schema.Tables);
        Assert.Equal("accounts", table.Name);
        Assert.Single(table.Columns);
        Assert.True(table.Columns[0].AutoIncrement);
        Assert.Equal("VARCHAR(100)", table.Columns[0].DataType);
        Assert.NotNull(table.PrimaryKey);
        Assert.Single(table.CheckConstraints);
        Assert.Single(schema.Views);
        Assert.Single(schema.Sequences);
    }

    private sealed class FakePostgresConnection : IDatabaseConnection
    {
        public string DialectName => "postgresql";
        public string ConnectionString => "Host=fake";
        public string? DatabaseProductName => "PostgreSQL";
        public string? DatabaseProductVersion => "17.0";

        public Task OpenAsync(CancellationToken ct = default) => Task.CompletedTask;
        public Task<IDatabaseTransaction> BeginTransactionAsync(CancellationToken ct = default) => throw new NotSupportedException();
        public Task<int> ExecuteNonQueryAsync(string sql, IReadOnlyList<SqlParameterValue>? parameters = null, IDatabaseTransaction? transaction = null, CancellationToken ct = default) => Task.FromResult(0);
        public Task<object?> ExecuteScalarAsync(string sql, IReadOnlyList<SqlParameterValue>? parameters = null, IDatabaseTransaction? transaction = null, CancellationToken ct = default) => Task.FromResult<object?>(1L);

        public Task<QueryResult> ExecuteQueryAsync(string sql, IReadOnlyList<SqlParameterValue>? parameters = null, IDatabaseTransaction? transaction = null, CancellationToken ct = default)
        {
            if (sql.Contains("obj_description(c.oid, 'pg_class') AS remarks") && sql.Contains("relkind IN ('r', 'p')"))
                return Task.FromResult(new QueryResult(["table_name", "remarks"], [["accounts", "User accounts"]]));
            if (sql.Contains("FROM information_schema.columns"))
                return Task.FromResult(new QueryResult(["table_name", "column_name", "data_type", "is_nullable", "column_default", "is_identity", "ordinal_position", "character_maximum_length", "numeric_precision", "numeric_scale"], [["accounts", "name", "character varying", "NO", null, "YES", 1, 100, null, null]]));
            if (sql.Contains("constraint_type = 'PRIMARY KEY'"))
                return Task.FromResult(new QueryResult(["table_name", "constraint_name", "column_name", "ordinal_position"], [["accounts", "pk_accounts", "name", 1]]));
            if (sql.Contains("con.contype = 'c'"))
                return Task.FromResult(new QueryResult(["table_name", "constraint_name", "definition"], [["accounts", "chk_name", "CHECK (length(name) > 0)"]]));
            if (sql.Contains("relkind = 'v'"))
                return Task.FromResult(new QueryResult(["view_name", "definition", "remarks"], [["v_accounts", "SELECT name FROM accounts", null]]));
            if (sql.Contains("pg_sequences"))
                return Task.FromResult(new QueryResult(["sequencename", "start_value", "increment_by", "min_value", "max_value", "cycle", "cache_size"], [["seq_accounts", 1L, 1L, 1L, 1000L, false, 1L]]));

            return Task.FromResult(QueryResult.Empty);
        }

        public void Dispose() { }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
