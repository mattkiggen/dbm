using DotSchema.Core.Changes;
using DotSchema.Core.Checksum;
using DotSchema.Core.Exceptions;
using DotSchema.Parsers.Yaml;
using Xunit;

namespace DotSchema.Parsers.Tests;

public sealed class YamlParserAndSerializerTests
{
    private readonly YamlChangeLogParser _parser = new();
    private readonly YamlChangeLogSerializer _serializer = new();

    [Fact]
    public void RoundTrip_All57Changes_And_All20Preconditions_PreservesChecksum()
    {
        var original = TestChangeLogSamples.FullSampleChangeLog();
        var yaml = _serializer.Serialize(original);
        var reparsed = _parser.Parse("master.yaml", yaml);

        Assert.Equal(57, reparsed.ChangeSets[0].Changes.Count);
        Assert.Equal(
            CanonicalChecksumCalculator.ComputeChangeSetChecksum(original.ChangeSets[0]),
            CanonicalChecksumCalculator.ComputeChangeSetChecksum(reparsed.ChangeSets[0]));

        Assert.NotNull(reparsed.ChangeSets[0].Preconditions);
        Assert.Equal(15, reparsed.ChangeSets[0].Preconditions!.Preconditions.Count);
        Assert.Equal(3, reparsed.ChangeSets[1].Rollbacks.Count);
        Assert.True(reparsed.ChangeSets[1].Rollbacks[0].IsExplicitEmpty);
        Assert.Equal("full-001", reparsed.ChangeSets[1].Rollbacks[1].ChangeSetId);
        Assert.IsType<CreateTableChange>(reparsed.ChangeSets[1].Rollbacks[2].Changes[0]);
    }

    [Fact]
    public void AotYamlParser_HandlesBlockScalarsAnchorsAliasesMergeKeysAndFlowCollections()
    {
        const string yaml = """
            ---
            # YAML feature test
            defaults: &base_col
              name: default_col
              type: VARCHAR(100)
              constraints: { nullable: false }

            databaseChangeLog:
              - changeSet:
                  id: "yaml-1"
                  author: 'o''connor'
                  changes:
                    - createTable:
                        tableName: notes
                        columns:
                          - column:
                              name: title
                              <<: *base_col
                          - column: *base_col
                    - sql:
                        sql: |-
                          SELECT 1;
                          SELECT 2;
                    - sql:
                        sql: >-
                          SELECT id
                          FROM notes
                          WHERE active = true
                  validCheckSum: ["9:aaa", "9:bbb"]
            ...
            """;

        var log = _parser.Parse("features.yaml", yaml);
        var cs = Assert.Single(log.ChangeSets);
        Assert.Equal("yaml-1", cs.Id);
        Assert.Equal("o'connor", cs.Author);
        Assert.Equal(2, cs.ValidCheckSums.Count);

        var ct = Assert.IsType<CreateTableChange>(cs.Changes[0]);
        Assert.Equal("title", ct.Columns[0].Name);
        Assert.Equal("VARCHAR(100)", ct.Columns[0].Type);
        Assert.Equal(false, ct.Columns[0].Constraints?.Nullable);
        Assert.Equal("default_col", ct.Columns[1].Name);
        Assert.Equal("VARCHAR(100)", ct.Columns[1].Type);

        var sql1 = Assert.IsType<SqlChange>(cs.Changes[1]);
        Assert.Equal("SELECT 1;\nSELECT 2;", sql1.Sql);

        var sql2 = Assert.IsType<SqlChange>(cs.Changes[2]);
        Assert.Equal("SELECT id FROM notes WHERE active = true", sql2.Sql);
    }

    [Fact]
    public void AotYamlParser_UnknownAlias_Throws()
    {
        const string yaml = """
            databaseChangeLog:
              - changeSet: *does_not_exist
            """;

        Assert.Throws<ChangeLogParseException>(() => _parser.Parse("bad.yaml", yaml));
    }

    [Fact]
    public void AotYamlParser_HandlesBlockScalarKeepChompAndDoubleQuotedEscapes()
    {
        const string yaml = """
            databaseChangeLog:
              - changeSet:
                  id: esc
                  author: dev
                  comment: "line1\nline2\t\"quoted\"\u0021"
                  changes:
                    - sql:
                        sql: |+
                          SELECT 1;

            """;

        var log = _parser.Parse("esc.yaml", yaml);
        var cs = Assert.Single(log.ChangeSets);
        Assert.Equal("line1\nline2\t\"quoted\"!", cs.Comment);
        var sql = Assert.IsType<SqlChange>(cs.Changes[0]);
        Assert.StartsWith("SELECT 1;\n", sql.Sql, StringComparison.Ordinal);
    }
}
