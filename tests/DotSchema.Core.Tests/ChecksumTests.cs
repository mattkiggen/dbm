using DotSchema.Core.Changes;
using DotSchema.Core.Checksum;
using DotSchema.Core.Model;
using Xunit;

namespace DotSchema.Core.Tests;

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
            CanonicalChecksumCalculator.HashCanonical(CanonicalWriter.NormalizeSql(sql)),
            CanonicalChecksumCalculator.ComputeRawSqlChecksum(sql));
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
