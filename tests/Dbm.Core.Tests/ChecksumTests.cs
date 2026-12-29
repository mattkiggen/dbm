using Dbm.Core.Changes;
using Dbm.Core.Checksum;
using Dbm.Core.Model;
using Xunit;

namespace Dbm.Core.Tests;

public sealed class ChecksumTests
{
    [Fact]
    public void ComputeChangeSetChecksum_ProducesLiquibaseV9FormatAndIsDeterministic()
    {
        var cs1 = new ChangeSet
        {
            Id = "1",
            Author = "alice",
            FilePath = "changelog.xml",
            Changes =
            [
                new CreateTableChange
                {
                    TableName = "users",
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
                            Name = "email",
                            Type = "VARCHAR(255)",
                            Constraints = new ConstraintsConfig { Unique = true, Nullable = false }
                        }
                    ]
                }
            ]
        };

        var hash1 = CanonicalChecksumCalculator.ComputeChangeSetChecksum(cs1);
        var hash2 = CanonicalChecksumCalculator.ComputeChangeSetChecksum(cs1);

        Assert.StartsWith("9:", hash1, StringComparison.Ordinal);
        Assert.Equal(34, hash1.Length); // "9:" + 32 hex chars
        Assert.Equal(hash1, hash2);
    }

    [Fact]
    public void ComputeChangeSetChecksum_NormalizesLineEndingsInSql()
    {
        var csUnix = new ChangeSet
        {
            Id = "2",
            Author = "bob",
            Changes = [new SqlChange { Sql = "SELECT 1;\nSELECT 2;\n" }]
        };
        var csWindows = new ChangeSet
        {
            Id = "2",
            Author = "bob",
            Changes = [new SqlChange { Sql = "SELECT 1;\r\nSELECT 2;\r\n" }]
        };

        Assert.Equal(
            CanonicalChecksumCalculator.ComputeChangeSetChecksum(csUnix),
            CanonicalChecksumCalculator.ComputeChangeSetChecksum(csWindows));
    }

    [Fact]
    public void ComputeChangeSetChecksum_DetectsChangeAndModifySqlMutations()
    {
        var baseCs = new ChangeSet
        {
            Id = "3",
            Author = "carol",
            Changes = [new DropTableChange { TableName = "orders" }]
        };
        var mutatedCs = baseCs with
        {
            Changes = [new DropTableChange { TableName = "orders", CascadeConstraints = true }]
        };
        var withModifySql = baseCs with
        {
            ModifySqlRules = [new ModifySqlRule { Mode = ModifySqlMode.Append, Value = " CASCADE" }]
        };

        var hBase = CanonicalChecksumCalculator.ComputeChangeSetChecksum(baseCs);
        var hMut = CanonicalChecksumCalculator.ComputeChangeSetChecksum(mutatedCs);
        var hMod = CanonicalChecksumCalculator.ComputeChangeSetChecksum(withModifySql);

        Assert.NotEqual(hBase, hMut);
        Assert.NotEqual(hBase, hMod);
        Assert.NotEqual(hMut, hMod);
    }

    [Fact]
    public void ComputeChangeSetChecksum_CachesOnRepeatAndResetsOnWithCopy()
    {
        var cs = new ChangeSet
        {
            Id = "cache-1",
            Author = "alice",
            Comment = "initial",
            Changes = [new SqlChange { Sql = "SELECT 1;\r\nSELECT 2;\rSELECT 3;" }]
        };

        var cold = CanonicalChecksumCalculator.ComputeChangeSetChecksum(cs);
        var repeat = CanonicalChecksumCalculator.ComputeChangeSetChecksum(cs);

        Assert.StartsWith("9:", cold, StringComparison.Ordinal);
        Assert.Equal(34, cold.Length);
        Assert.Equal(cold, repeat);
        Assert.Same(cold, repeat); // served from CachedChecksum

        // Record `with` copy constructor resets CachedChecksum
        var copiedSameContent = cs with { Comment = "x" };
        var recomputed = CanonicalChecksumCalculator.ComputeChangeSetChecksum(copiedSameContent);
        Assert.Equal(cold, recomputed);
        Assert.NotSame(cold, recomputed);

        // Mutating Changes produces a new checksum instead of inheriting a stale cache
        var copiedDifferentChanges = cs with { Changes = [new SqlChange { Sql = "SELECT 99;" }] };
        var mutatedHash = CanonicalChecksumCalculator.ComputeChangeSetChecksum(copiedDifferentChanges);
        Assert.NotEqual(cold, mutatedHash);
    }

    [Fact]
    public void ComputeChecksum_MatchesHashCanonicalAcrossTypesAndUnicode()
    {
        var change = new CreateTableChange
        {
            TableName = "t_café",
            Remarks = "line1\r\nline2\rline3\n\t\"quoted\"\\slash",
            Columns =
            [
                new ColumnConfig
                {
                    Name = "id",
                    Type = "BIGINT",
                    StartWith = 100L,
                    Position = 1,
                    AutoIncrement = true,
                    Constraints = new ConstraintsConfig { PrimaryKey = true, Nullable = false }
                }
            ]
        };

        Assert.Equal(
            CanonicalChecksumCalculator.HashCanonical(change.CanonicalSerialize()),
            CanonicalChecksumCalculator.ComputeChangeChecksum(change));

        const string sql = "  SELECT 'café'\r\n  FROM t\r  WHERE x = 1;  ";
        Assert.Equal(
            CanonicalChecksumCalculator.HashCanonical("SELECT'café'FROMtWHEREx=1;"),
            CanonicalChecksumCalculator.ComputeRawSqlChecksum(sql));
    }

    [Fact]
    public void ComputeChecksum_MatchesLiquibaseV9GoldenHashesBitForBit()
    {
        // 1. createTable
        var createTable = new CreateTableChange
        {
            TableName = "users",
            Columns =
            [
                new ColumnConfig
                {
                    Name = "id",
                    Type = "INT",
                    Constraints = new ConstraintsConfig { PrimaryKey = true, Nullable = false }
                },
                new ColumnConfig
                {
                    Name = "email",
                    Type = "VARCHAR(200)",
                    Constraints = new ConstraintsConfig { Nullable = false, Unique = true }
                }
            ]
        };
        Assert.Equal("9:c48d035d44213c7096e7323316063100", CanonicalChecksumCalculator.ComputeChangeChecksum(createTable));
        Assert.Equal("9:0e3cc451395be967d633b49e0756d723", CanonicalChecksumCalculator.ComputeChangeSetChecksum(new ChangeSet { Id = "1", Author = "interop", Changes = [createTable] }));

        // 2. addColumn
        var addColumn = new AddColumnChange
        {
            TableName = "users",
            Columns = [new ColumnConfig { Name = "display_name", Type = "VARCHAR(100)" }]
        };
        Assert.Equal("9:84cd6de413b478e833dc4d948fa8e3b4", CanonicalChecksumCalculator.ComputeChangeChecksum(addColumn));
        Assert.Equal("9:7c6b1052ec740de98f19c56918d57a03", CanonicalChecksumCalculator.ComputeChangeSetChecksum(new ChangeSet { Id = "2", Author = "interop", Changes = [addColumn] }));

        // 3. sql
        var sqlChange = new SqlChange { Sql = "INSERT INTO users (id, email, display_name) VALUES (1, 'a@example.com', 'Alice');" };
        Assert.Equal("9:e5fb9428c7ee6964208bd14c0f2ea78b", CanonicalChecksumCalculator.ComputeChangeChecksum(sqlChange));
        Assert.Equal("9:36f02ee9c3ec8941c10157e8085c574f", CanonicalChecksumCalculator.ComputeChangeSetChecksum(new ChangeSet { Id = "3", Author = "interop", Changes = [sqlChange] }));

        // 4. createIndex
        var createIndex = new CreateIndexChange
        {
            TableName = "users",
            IndexName = "idx_users_email",
            Unique = true,
            Columns = [new ColumnConfig { Name = "email" }]
        };
        Assert.Equal("9:2a05d92570600097ecfca03ea8e6464b", CanonicalChecksumCalculator.ComputeChangeChecksum(createIndex));
        Assert.Equal("9:76faee4e03bb7d41345f37ec0f789b0c", CanonicalChecksumCalculator.ComputeChangeSetChecksum(new ChangeSet { Id = "4", Author = "interop", Changes = [createIndex] }));

        // 5. insert
        var insert = new InsertChange
        {
            TableName = "users",
            Columns =
            [
                new ColumnConfig { Name = "id", ValueNumeric = "1" },
                new ColumnConfig { Name = "email", Value = "a@b.com" }
            ]
        };
        Assert.Equal("9:c951611a88f13ead6f3263cdd8270d9f", CanonicalChecksumCalculator.ComputeChangeChecksum(insert));
        Assert.Equal("9:d1bb98b45f2a5b5ca830eabf09e5d46a", CanonicalChecksumCalculator.ComputeChangeSetChecksum(new ChangeSet { Id = "5", Author = "interop", Changes = [insert] }));

        // 6. update
        var update = new UpdateChange
        {
            TableName = "users",
            Where = "id = 1",
            Columns = [new ColumnConfig { Name = "email", Value = "b@b.com" }]
        };
        Assert.Equal("9:6eb69b7da3d424367b56d0abd75e50b2", CanonicalChecksumCalculator.ComputeChangeChecksum(update));
        Assert.Equal("9:328a1b1aba583ae441bb014be9c205d9", CanonicalChecksumCalculator.ComputeChangeSetChecksum(new ChangeSet { Id = "6", Author = "interop", Changes = [update] }));

        // 7. delete
        var delete = new DeleteChange { TableName = "users", Where = "id = 1" };
        Assert.Equal("9:21c147d4b684f6c09dc35b86de0e27c5", CanonicalChecksumCalculator.ComputeChangeChecksum(delete));
        Assert.Equal("9:b8927595cea3ebf38f8508b7d5d8211b", CanonicalChecksumCalculator.ComputeChangeSetChecksum(new ChangeSet { Id = "7", Author = "interop", Changes = [delete] }));

        // 8. createView
        var createView = new CreateViewChange
        {
            ViewName = "v_users",
            ReplaceIfExists = true,
            SelectQuery = "SELECT id, email FROM users"
        };
        Assert.Equal("9:b6acaf270be29a48a5a4c2f8bc306c1a", CanonicalChecksumCalculator.ComputeChangeChecksum(createView));
        Assert.Equal("9:0bbc4196aaff17f2a678ed8e79d934e2", CanonicalChecksumCalculator.ComputeChangeSetChecksum(new ChangeSet { Id = "8", Author = "interop", Changes = [createView] }));

        // 9. createSequence
        var createSeq = new CreateSequenceChange { SequenceName = "seq_users", StartValue = 1, IncrementBy = 1 };
        Assert.Equal("9:19d746a60173b2f26be07deb59a3639b", CanonicalChecksumCalculator.ComputeChangeChecksum(createSeq));
        Assert.Equal("9:9f016d32310d8414b49d12747d1dc53d", CanonicalChecksumCalculator.ComputeChangeSetChecksum(new ChangeSet { Id = "9", Author = "interop", Changes = [createSeq] }));

        // 10. tagDatabase
        var tag = new TagDatabaseChange { Tag = "v1.0" };
        Assert.Equal("9:ad2dc040c0dbde31f9d6909f1c260f59", CanonicalChecksumCalculator.ComputeChangeChecksum(tag));
        Assert.Equal("9:38bb4793a6a4fbb48375b4027cd6f472", CanonicalChecksumCalculator.ComputeChangeSetChecksum(new ChangeSet { Id = "10", Author = "interop", Changes = [tag] }));

        // 11. addForeignKeyConstraint
        var fk = new AddForeignKeyConstraintChange
        {
            BaseTableName = "orders",
            BaseColumnNames = "user_id",
            ConstraintName = "fk_orders_user",
            ReferencedTableName = "users",
            ReferencedColumnNames = "id"
        };
        Assert.Equal("9:814efe89e0a38a0946c844cc317bb4bf", CanonicalChecksumCalculator.ComputeChangeChecksum(fk));
        Assert.Equal("9:8ee2562e91028c27973b507f5004ae4e", CanonicalChecksumCalculator.ComputeChangeSetChecksum(new ChangeSet { Id = "11", Author = "interop", Changes = [fk] }));

        // 12. dropTable
        var dropTable = new DropTableChange { TableName = "temp_tbl" };
        Assert.Equal("9:25a8b545dae998b9f7cbfcf5dac566ae", CanonicalChecksumCalculator.ComputeChangeChecksum(dropTable));
        Assert.Equal("9:af287a89bf7b1715656f6bb7192837db", CanonicalChecksumCalculator.ComputeChangeSetChecksum(new ChangeSet { Id = "12", Author = "interop", Changes = [dropTable] }));

        // 13 & 14. modifySql visitors
        var prepend = new ModifySqlRule { Mode = ModifySqlMode.Prepend, Value = "/* hdr */ ", Dbms = "postgresql" };
        Assert.Equal("9:eb3ce51e313af928792c25517f297174", CanonicalChecksumCalculator.ComputeModifySqlChecksum(prepend));

        var replace = new ModifySqlRule { Mode = ModifySqlMode.Replace, Replace = "VARCHAR", With = "TEXT", Context = "dev" };
        Assert.Equal("9:fd148c75afccc93a1c42c8b6afd72195", CanonicalChecksumCalculator.ComputeModifySqlChecksum(replace));
    }

    [Fact]
    public void ValidCheckSumMatcher_HandlesExactAnyWildcardAndCleared()
    {
        const string computed = "9:0123456789abcdef0123456789abcdef";
        const string different = "9:fedcba9876543210fedcba9876543210";

        Assert.True(ValidCheckSumMatcher.IsValid(computed, computed));
        Assert.True(ValidCheckSumMatcher.IsValid(computed, computed.ToUpperInvariant()));
        Assert.True(ValidCheckSumMatcher.IsValid(computed, null));
        Assert.True(ValidCheckSumMatcher.IsValid(computed, ""));
        Assert.False(ValidCheckSumMatcher.IsValid(computed, different));
        Assert.True(ValidCheckSumMatcher.IsValid(computed, different, ["ANY"]));
        Assert.True(ValidCheckSumMatcher.IsValid(computed, different, ["*"]));
        Assert.True(ValidCheckSumMatcher.IsValid(computed, different, [computed]));
        Assert.True(ValidCheckSumMatcher.IsValid(computed, different, [different]));
        Assert.False(ValidCheckSumMatcher.IsValid(computed, different, ["9:aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa"]));
    }
}
