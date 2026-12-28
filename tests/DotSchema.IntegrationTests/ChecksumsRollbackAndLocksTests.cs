using DotSchema.Core.Abstractions;
using DotSchema.Core.Exceptions;
using DotSchema.Core.Model;
using Xunit;

namespace DotSchema.IntegrationTests;

public sealed class ChecksumsRollbackAndLocksTests
{
    [Fact]
    public async Task Checksums_RunOnChange_RunAlways_ValidCheckSum_ClearChecksums_Sync_And_MarkNextRan()
    {
        using var ws = new TestWorkspace();

        ws.WriteFile("cs.xml", """
            <databaseChangeLog>
              <changeSet id="1" author="dev">
                <createTable tableName="events">
                  <column name="id" type="INT"><constraints primaryKey="true"/></column>
                  <column name="kind" type="VARCHAR(50)"/>
                </createTable>
              </changeSet>
              <changeSet id="2" author="dev" runOnChange="true">
                <sql>DELETE FROM events WHERE id = 100; INSERT INTO events (id, kind) VALUES (100, 'v1');</sql>
              </changeSet>
              <changeSet id="3" author="dev" runAlways="true">
                <sql>DELETE FROM events WHERE id = 200; INSERT INTO events (id, kind) VALUES (200, 'always');</sql>
              </changeSet>
            </databaseChangeLog>
            """);

        var cfg = ws.Config("cs.xml");

        // Initial run
        var run1 = await ws.Service.UpdateAsync(new UpdateRequest(cfg));
        Assert.Equal(3, run1.ExecutedChangeSets.Count);
        Assert.Equal("v1", await ws.QueryScalarAsync("SELECT kind FROM events WHERE id = 100"));

        // Calculate checksum for changeset 1
        var calc = await ws.Service.CalculateChecksumAsync(new CalculateChecksumRequest(cfg, "cs.xml::1::dev"));
        Assert.StartsWith("9:", calc.Checksum);

        // Second run with no changes -> only runAlways (id=3) reruns
        var run2 = await ws.Service.UpdateAsync(new UpdateRequest(cfg));
        var rerunAlways = Assert.Single(run2.ExecutedChangeSets);
        Assert.Equal("3", rerunAlways.Id);
        Assert.Equal(ExecType.Reran, rerunAlways.ExecType);

        // Modify runOnChange changeset (id=2) -> reruns automatically
        ws.WriteFile("cs.xml", """
            <databaseChangeLog>
              <changeSet id="1" author="dev">
                <createTable tableName="events">
                  <column name="id" type="INT"><constraints primaryKey="true"/></column>
                  <column name="kind" type="VARCHAR(50)"/>
                </createTable>
              </changeSet>
              <changeSet id="2" author="dev" runOnChange="true">
                <sql>DELETE FROM events WHERE id = 100; INSERT INTO events (id, kind) VALUES (100, 'v2');</sql>
              </changeSet>
              <changeSet id="3" author="dev" runAlways="true">
                <sql>DELETE FROM events WHERE id = 200; INSERT INTO events (id, kind) VALUES (200, 'always');</sql>
              </changeSet>
            </databaseChangeLog>
            """);

        var run3 = await ws.Service.UpdateAsync(new UpdateRequest(cfg));
        Assert.Equal(["2", "3"], run3.ExecutedChangeSets.Select(c => c.Id));
        Assert.Equal("v2", await ws.QueryScalarAsync("SELECT kind FROM events WHERE id = 100"));

        // Modify normal changeset (id=1) without validCheckSum -> fails checksum validation
        ws.WriteFile("cs.xml", """
            <databaseChangeLog>
              <changeSet id="1" author="dev">
                <createTable tableName="events">
                  <column name="id" type="INT"><constraints primaryKey="true"/></column>
                  <column name="kind" type="VARCHAR(100)"/>
                </createTable>
              </changeSet>
              <changeSet id="2" author="dev" runOnChange="true">
                <sql>DELETE FROM events WHERE id = 100; INSERT INTO events (id, kind) VALUES (100, 'v2');</sql>
              </changeSet>
              <changeSet id="3" author="dev" runAlways="true">
                <sql>DELETE FROM events WHERE id = 200; INSERT INTO events (id, kind) VALUES (200, 'always');</sql>
              </changeSet>
            </databaseChangeLog>
            """);

        await Assert.ThrowsAsync<ChecksumValidationException>(() =>
            ws.Service.UpdateAsync(new UpdateRequest(cfg)));
        var badVal = await ws.Service.ValidateAsync(cfg);
        Assert.False(badVal.IsValid);

        // Add <validCheckSum>ANY</validCheckSum> -> validation & update pass
        ws.WriteFile("cs.xml", """
            <databaseChangeLog>
              <changeSet id="1" author="dev">
                <validCheckSum>ANY</validCheckSum>
                <createTable tableName="events">
                  <column name="id" type="INT"><constraints primaryKey="true"/></column>
                  <column name="kind" type="VARCHAR(100)"/>
                </createTable>
              </changeSet>
              <changeSet id="2" author="dev" runOnChange="true">
                <sql>DELETE FROM events WHERE id = 100; INSERT INTO events (id, kind) VALUES (100, 'v2');</sql>
              </changeSet>
              <changeSet id="3" author="dev" runAlways="true">
                <sql>DELETE FROM events WHERE id = 200; INSERT INTO events (id, kind) VALUES (200, 'always');</sql>
              </changeSet>
            </databaseChangeLog>
            """);

        var validWithAny = await ws.Service.ValidateAsync(cfg);
        Assert.True(validWithAny.IsValid);

        // Clear checksums -> remove validCheckSum -> next update recomputes & succeeds
        var clearRes = await ws.Service.ClearChecksumsAsync(cfg);
        Assert.True(clearRes.Success);

        ws.WriteFile("cs.xml", """
            <databaseChangeLog>
              <changeSet id="1" author="dev">
                <createTable tableName="events">
                  <column name="id" type="INT"><constraints primaryKey="true"/></column>
                  <column name="kind" type="VARCHAR(100)"/>
                </createTable>
              </changeSet>
              <changeSet id="2" author="dev" runOnChange="true">
                <sql>DELETE FROM events WHERE id = 100; INSERT INTO events (id, kind) VALUES (100, 'v2');</sql>
              </changeSet>
              <changeSet id="3" author="dev">
                <sql>DELETE FROM events WHERE id = 200; INSERT INTO events (id, kind) VALUES (200, 'always');</sql>
              </changeSet>
              <changeSet id="4" author="dev">
                <createTable tableName="sync_only_1"><column name="id" type="INT"/></createTable>
              </changeSet>
              <changeSet id="5" author="dev">
                <createTable tableName="sync_only_2"><column name="id" type="INT"/></createTable>
              </changeSet>
            </databaseChangeLog>
            """);

        // mark-next-changeset-ran marks id=4 without creating table sync_only_1
        var markNext = await ws.Service.MarkNextChangeSetRanAsync(cfg);
        Assert.True(markNext.Success);
        Assert.Contains(markNext.ExecutedChangeSets, c => c.Id == "4");

        // changelog-sync marks remaining pending (id=5) without creating sync_only_2
        var sync = await ws.Service.ChangeLogSyncAsync(new UpdateRequest(cfg));
        Assert.True(sync.Success);
        Assert.Contains(sync.ExecutedChangeSets, c => c.Id == "5");

        var intro = ws.Dialects.IntrospectorRegistry.GetByDialect("sqlite");
        var driver = ws.Dialects.DriverRegistry.GetDriver(ws.SqliteUrl);
        await using var conn = driver.CreateConnection(ws.SqliteUrl);
        await conn.OpenAsync();
        Assert.False(await intro.TableExistsAsync(conn, null, "sync_only_1"));
        Assert.False(await intro.TableExistsAsync(conn, null, "sync_only_2"));

        // Status is now 0 pending
        var status = await ws.Service.StatusAsync(new StatusRequest(cfg));
        Assert.Equal(0, status.PendingCount);
    }

    [Fact]
    public async Task FullRollbackLifecycle_Tag_Count_OneChangeSet_ToDate_FutureRollback_And_UpdateTestingRollback()
    {
        using var ws = new TestWorkspace();

        ws.WriteFile("rb.xml", """
            <databaseChangeLog>
              <changeSet id="1" author="dev">
                <createTable tableName="rb_t1">
                  <column name="id" type="INT"><constraints primaryKey="true"/></column>
                </createTable>
              </changeSet>
              <changeSet id="2" author="dev">
                <createTable tableName="rb_t2">
                  <column name="id" type="INT"><constraints primaryKey="true"/></column>
                </createTable>
              </changeSet>
              <changeSet id="3" author="dev">
                <sql>INSERT INTO rb_t1 (id) VALUES (42);</sql>
                <rollback>DELETE FROM rb_t1 WHERE id = 42;</rollback>
              </changeSet>
              <changeSet id="4" author="dev">
                <sql>CREATE TABLE rb_manual (id INT);</sql>
                <rollback>
                  <dropTable tableName="rb_manual"/>
                </rollback>
              </changeSet>
              <changeSet id="5" author="dev">
                <sql>SELECT 1;</sql>
                <rollback/>
              </changeSet>
            </databaseChangeLog>
            """);

        var cfg = ws.Config("rb.xml");

        // 1. future-rollback-sql before any deployment
        var futureSql = await ws.Service.FutureRollbackSqlAsync(new FutureRollbackRequest(cfg));
        Assert.Equal(5, futureSql.IncludedChangeSets.Count);
        Assert.Contains("DROP TABLE rb_manual", futureSql.Sql);
        Assert.Contains("DELETE FROM rb_t1 WHERE id = 42", futureSql.Sql);
        Assert.Contains("DROP TABLE rb_t2", futureSql.Sql);
        Assert.Contains("DROP TABLE rb_t1", futureSql.Sql);

        // 2. update-testing-rollback: deploys all 5, rolls all 5 back, re-deploys all 5
        var utr = await ws.Service.UpdateTestingRollbackAsync(new UpdateRequest(cfg));
        Assert.True(utr.Success);
        Assert.Equal(5, utr.ExecutedChangeSets.Count);
        Assert.Equal(1L, await ws.QueryScalarAsync("SELECT COUNT(*) FROM rb_t1 WHERE id = 42"));

        // 3. rollback-count (last 2: id=5 empty rollback, id=4 drop rb_manual)
        var rbCount = await ws.Service.RollbackCountAsync(new RollbackCountRequest(cfg, 2));
        Assert.True(rbCount.Success);
        Assert.Equal(["5", "4"], rbCount.RolledBackChangeSets.Select(c => c.Id));

        // 4. Tag current DB state (at id=3), then re-apply id=4 & id=5, then rollback to tag
        var tagRes = await ws.Service.TagAsync(new TagRequest(cfg, "release-1.0"));
        Assert.True(tagRes.Success);
        Assert.True((await ws.Service.TagExistsAsync(new TagRequest(cfg, "release-1.0"))).Exists);
        Assert.False((await ws.Service.TagExistsAsync(new TagRequest(cfg, "release-9.9"))).Exists);

        await ws.Service.UpdateAsync(new UpdateRequest(cfg));
        Assert.Equal(5, (await ws.Service.HistoryAsync(cfg)).Deployments.Count);

        var rbTag = await ws.Service.RollbackAsync(new RollbackToTagRequest(cfg, "release-1.0"));
        Assert.True(rbTag.Success);
        Assert.Equal(["5", "4"], rbTag.RolledBackChangeSets.Select(c => c.Id));
        Assert.Equal(3, (await ws.Service.HistoryAsync(cfg)).Deployments.Count);

        // 5. rollback-one-changeset (id=3)
        var rbOne = await ws.Service.RollbackOneChangeSetAsync(new RollbackOneChangeSetRequest(cfg, "3", "dev"));
        Assert.True(rbOne.Success);
        Assert.Equal(0L, await ws.QueryScalarAsync("SELECT COUNT(*) FROM rb_t1"));
        Assert.Equal(2, (await ws.Service.HistoryAsync(cfg)).Deployments.Count);

        // 6. rollback-to-date (before everything ran -> rolls back id=2 and id=1)
        var rbDate = await ws.Service.RollbackToDateAsync(new RollbackToDateRequest(cfg, DateTimeOffset.UtcNow.AddHours(-1)));
        Assert.True(rbDate.Success);
        Assert.Equal(["2", "1"], rbDate.RolledBackChangeSets.Select(c => c.Id));
        Assert.Empty((await ws.Service.HistoryAsync(cfg)).Deployments);
    }

    [Fact]
    public async Task LockContention_ListLocks_ReleaseLocks_ExecuteSql_And_DropAll()
    {
        using var ws = new TestWorkspace();

        ws.WriteFile("lock.xml", """
            <databaseChangeLog>
              <changeSet id="1" author="dev">
                <createTable tableName="locked_tbl">
                  <column name="id" type="INT"><constraints primaryKey="true"/></column>
                </createTable>
              </changeSet>
            </databaseChangeLog>
            """);

        var cfg = ws.Config("lock.xml", lockWaitSeconds: 0);

        // Initial update creates tables and releases lock
        await ws.Service.UpdateAsync(new UpdateRequest(cfg));

        var locksBefore = await ws.Service.ListLocksAsync(cfg);
        var lockRow = Assert.Single(locksBefore.Locks);
        Assert.False(lockRow.Locked);

        // Simulate held lock by another process
        await ws.ExecuteRawAsync("UPDATE DATABASECHANGELOGLOCK SET LOCKED = 1, LOCKGRANTED = '2026-01-01 00:00:00', LOCKEDBY = 'other-host (pid 999)' WHERE ID = 1");

        var locksHeld = await ws.Service.ListLocksAsync(cfg);
        Assert.True(Assert.Single(locksHeld.Locks).Locked);
        Assert.Equal("other-host (pid 999)", locksHeld.Locks[0].LockedBy);

        // Concurrent update must fail with LockException when lock wait is 0s
        ws.WriteFile("lock2.xml", """
            <databaseChangeLog>
              <changeSet id="2" author="dev">
                <createTable tableName="locked_tbl_2">
                  <column name="id" type="INT"/>
                </createTable>
              </changeSet>
            </databaseChangeLog>
            """);
        await Assert.ThrowsAsync<LockException>(() =>
            ws.Service.UpdateAsync(new UpdateRequest(ws.Config("lock2.xml", lockWaitSeconds: 0))));

        // Release locks and verify update now succeeds
        var release = await ws.Service.ReleaseLocksAsync(cfg);
        Assert.True(release.Success);
        Assert.False(Assert.Single((await ws.Service.ListLocksAsync(cfg)).Locks).Locked);

        var afterRelease = await ws.Service.UpdateAsync(new UpdateRequest(ws.Config("lock2.xml", lockWaitSeconds: 5)));
        Assert.True(afterRelease.Success);

        // execute-sql ad-hoc query
        var execRes = await ws.Service.ExecuteSqlAsync(new ExecuteSqlRequest(cfg, Sql: "INSERT INTO locked_tbl (id) VALUES (7); SELECT id FROM locked_tbl;"));
        Assert.True(execRes.Success);
        Assert.Equal(2, execRes.StatementsExecuted);
        Assert.Contains(execRes.OutputLines, l => l.Contains('7'));

        // drop-all drops all tables
        var dropRes = await ws.Service.DropAllAsync(new DropAllRequest(cfg));
        Assert.True(dropRes.Success);

        var snapAfterDrop = await ws.Service.SnapshotAsync(new SnapshotRequest(cfg, "json"));
        Assert.Empty(snapAfterDrop.Snapshot.Schemas.SelectMany(s => s.Tables));
    }
}
