using DotSchema.Core.Abstractions;
using DotSchema.Core.Sql;
using DotSchema.Dialects.Drivers;
using DotSchema.Dialects.Introspection;
using Xunit;

namespace DotSchema.Dialects.Tests;

public sealed class OfflineDriverAndLiveSqliteTests
{
    [Fact]
    public async Task OfflineDriver_PersistsCsvAndCapturesSql()
    {
        var tempCsv = Path.Combine(Path.GetTempPath(), $"dotschema_offline_{Guid.NewGuid():N}.csv");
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
                Assert.True(File.Exists(tempCsv));
            }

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
    public async Task LiveSqlite_TransactionsParameterizedQueriesAndFullIntrospection()
    {
        var services = DotSchemaDialectsFactory.Create();
        var driver = services.DriverRegistry.GetDriver("jdbc:sqlite::memory:");
        await using var conn = driver.CreateConnection("jdbc:sqlite::memory:");
        await conn.OpenAsync();

        // Create schema with PK, AUTOINCREMENT, FK, UQ, CHECK, INDEX, VIEW
        await conn.ExecuteNonQueryAsync("""
            CREATE TABLE users (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                email TEXT NOT NULL UNIQUE,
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
        Assert.Equal(3, users.Columns.Count);
        Assert.True(users.Columns.Single(c => c.Name == "id").AutoIncrement);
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
