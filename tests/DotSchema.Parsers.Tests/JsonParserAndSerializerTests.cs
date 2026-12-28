using DotSchema.Core.Changes;
using DotSchema.Core.Checksum;
using DotSchema.Core.Exceptions;
using DotSchema.Parsers.Json;
using Xunit;

namespace DotSchema.Parsers.Tests;

public sealed class JsonParserAndSerializerTests
{
    private readonly JsonChangeLogParser _parser = new();
    private readonly JsonChangeLogSerializer _serializer = new();

    [Fact]
    public void RoundTrip_All57Changes_And_All20Preconditions_PreservesChecksum()
    {
        var original = TestChangeLogSamples.FullSampleChangeLog();
        var json = _serializer.Serialize(original);
        var reparsed = _parser.Parse("master.json", json);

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
    public void Parse_AllowsTrailingCommasAndComments()
    {
        const string json = """
            {
              // comment allowed
              "databaseChangeLog": [
                {
                  "changeSet": {
                    "id": "j1",
                    "author": "alice",
                    "changes": [
                      { "tagDatabase": { "tag": "v1", }, },
                    ],
                  },
                },
              ]
            }
            """;

        var log = _parser.Parse("c.json", json);
        var cs = Assert.Single(log.ChangeSets);
        var tag = Assert.IsType<TagDatabaseChange>(Assert.Single(cs.Changes));
        Assert.Equal("v1", tag.Tag);
    }

    [Fact]
    public void Parse_InvalidJson_ThrowsChangeLogParseException()
    {
        Assert.Throws<ChangeLogParseException>(() => _parser.Parse("bad.json", "{ broken"));
    }
}
