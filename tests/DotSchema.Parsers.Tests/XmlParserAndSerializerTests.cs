using DotSchema.Core.Changes;
using DotSchema.Core.Checksum;
using DotSchema.Core.Exceptions;
using DotSchema.Core.Expressions;
using DotSchema.Core.Model;
using DotSchema.Core.Preconditions;
using DotSchema.Parsers.Xml;
using Xunit;

namespace DotSchema.Parsers.Tests;

public sealed class XmlParserAndSerializerTests
{
    private readonly XmlChangeLogParser _parser = new();
    private readonly XmlChangeLogSerializer _serializer = new();

    [Fact]
    public void RoundTrip_All57Changes_And_All20Preconditions_PreservesChecksumAndMetadata()
    {
        var original = TestChangeLogSamples.FullSampleChangeLog();
        var xml = _serializer.Serialize(original);

        Assert.Contains(XmlChangeLogSerializer.LiquibaseNamespace, xml, StringComparison.Ordinal);

        var reparsed = _parser.Parse("master.xml", xml);

        Assert.Equal(original.LogicalFilePath, reparsed.LogicalFilePath);
        Assert.Equal(original.ObjectQuotingStrategy, reparsed.ObjectQuotingStrategy);
        Assert.Equal(original.Context, reparsed.Context);
        Assert.Equal(original.Labels, reparsed.Labels);
        Assert.Single(reparsed.Properties);
        Assert.Single(reparsed.Includes);
        Assert.Single(reparsed.IncludeAlls);
        Assert.Single(reparsed.ModifySqlRules);
        Assert.Equal(2, reparsed.ChangeSets.Count);

        var origCs = original.ChangeSets[0];
        var parsedCs = reparsed.ChangeSets[0];

        Assert.Equal(57, parsedCs.Changes.Count);
        Assert.Equal(origCs.ValidCheckSums, parsedCs.ValidCheckSums);
        Assert.Equal(origCs.Comment, parsedCs.Comment);
        Assert.Equal(origCs.RunAlways, parsedCs.RunAlways);
        Assert.Equal(origCs.RunOnChange, parsedCs.RunOnChange);
        Assert.Equal(origCs.FailOnError, parsedCs.FailOnError);
        Assert.Equal(origCs.RunInTransaction, parsedCs.RunInTransaction);
        Assert.Equal(origCs.OnValidationFail, parsedCs.OnValidationFail);
        Assert.Equal(origCs.RunOrder, parsedCs.RunOrder);
        Assert.Equal(origCs.ObjectQuotingStrategy, parsedCs.ObjectQuotingStrategy);
        Assert.Equal(origCs.Created, parsedCs.Created);
        Assert.Equal(origCs.RunWith, parsedCs.RunWith);
        Assert.Equal(CanonicalChecksumCalculator.ComputeChangeSetChecksum(origCs), CanonicalChecksumCalculator.ComputeChangeSetChecksum(parsedCs));

        // Verify all 20 precondition types were parsed (nested + flat)
        Assert.NotNull(parsedCs.Preconditions);
        Assert.Equal(PreconditionOnFail.MarkRan, parsedCs.Preconditions!.OnFail);
        Assert.Equal(PreconditionOnError.Warn, parsedCs.Preconditions.OnError);
        Assert.Equal(PreconditionOnSqlOutput.Test, parsedCs.Preconditions.OnSqlOutput);
        Assert.Equal("Precondition failed", parsedCs.Preconditions.OnFailMessage);
        Assert.Equal("Precondition errored", parsedCs.Preconditions.OnErrorMessage);
        Assert.Equal(15, parsedCs.Preconditions.Preconditions.Count);

        // Verify rollback variants
        var rbCs = reparsed.ChangeSets[1];
        Assert.Equal(3, rbCs.Rollbacks.Count);
        Assert.True(rbCs.Rollbacks[0].IsExplicitEmpty);
        Assert.Equal("full-001", rbCs.Rollbacks[1].ChangeSetId);
        Assert.Equal("tester", rbCs.Rollbacks[1].ChangeSetAuthor);
        Assert.Equal("master", rbCs.Rollbacks[1].ChangeSetPath);
        Assert.IsType<CreateTableChange>(rbCs.Rollbacks[2].Changes[0]);
    }

    [Fact]
    public void Parse_XmlWithNamespaceAndPropertySubstitution_Succeeds()
    {
        const string xml = """
            <?xml version="1.0" encoding="UTF-8"?>
            <databaseChangeLog xmlns="http://www.liquibase.org/xml/ns/dbchangelog">
                <changeSet id="1" author="alice">
                    <createTable tableName="${tbl}">
                        <column name="id" type="${idType}">
                            <constraints primaryKey="true" nullable="false"/>
                        </column>
                    </createTable>
                    <sql>INSERT INTO ${tbl}(id) VALUES (1);<comment>seed</comment></sql>
                    <rollback>DROP TABLE ${tbl};</rollback>
                </changeSet>
            </databaseChangeLog>
            """;

        var props = new PropertySubstitutor(new Dictionary<string, string>
        {
            ["tbl"] = "items",
            ["idType"] = "INTEGER"
        });

        var log = _parser.Parse("test.xml", xml, props);
        var cs = Assert.Single(log.ChangeSets);
        var ct = Assert.IsType<CreateTableChange>(cs.Changes[0]);
        Assert.Equal("items", ct.TableName);
        Assert.Equal("INTEGER", ct.Columns[0].Type);
        Assert.True(ct.Columns[0].Constraints?.PrimaryKey);

        var sql = Assert.IsType<SqlChange>(cs.Changes[1]);
        Assert.Equal("INSERT INTO items(id) VALUES (1);", sql.Sql);
        Assert.Equal("seed", sql.Comment);
        Assert.Equal("DROP TABLE items;", cs.Rollbacks[0].RawSql);
    }

    [Fact]
    public void Parse_InvalidXml_ThrowsChangeLogParseException()
    {
        Assert.Throws<ChangeLogParseException>(() => _parser.Parse("bad.xml", "<notClosed>"));
    }

    [Fact]
    public void Parse_UnknownChangeElement_ThrowsChangeLogParseException()
    {
        const string xml = """
            <databaseChangeLog>
                <changeSet id="1" author="a"><doesNotExist foo="bar"/></changeSet>
            </databaseChangeLog>
            """;

        Assert.Throws<ChangeLogParseException>(() => _parser.Parse("unknown.xml", xml));
    }
}
