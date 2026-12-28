using DotSchema.Core.Exceptions;
using DotSchema.Core.Expressions;
using Xunit;

namespace DotSchema.Core.Tests;

public sealed class ExpressionsTests
{
    [Theory]
    [InlineData("dev", "dev", true)]
    [InlineData("dev", "prod", false)]
    [InlineData("DEV", "dev", true)]
    [InlineData("dev and test", "dev,test", true)]
    [InlineData("dev and test", "dev", false)]
    [InlineData("dev or test", "test", true)]
    [InlineData("dev, test", "test", true)]
    [InlineData("!prod", "dev", true)]
    [InlineData("!prod", "prod", false)]
    [InlineData("not prod", "dev", true)]
    [InlineData("not prod", "prod", false)]
    [InlineData("(dev or qa) and !prod", "qa", true)]
    [InlineData("(dev or qa) and !prod", "qa,prod", false)]
    [InlineData("a or b and c", "a", true)]
    [InlineData("a or b and c", "b", false)]
    [InlineData("a or b and c", "b,c", true)]
    [InlineData("(a or b) and c", "a", false)]
    [InlineData("(a or b) and c", "a,c", true)]
    [InlineData("!!dev", "dev", true)]
    [InlineData("'my context' and dev", "my context,dev", true)]
    public void BooleanExpressionEvaluator_EvaluatesCorrectly(string expr, string activeCsv, bool expected)
    {
        var active = new HashSet<string>(
            BooleanExpressionEvaluator.ParseTermList(activeCsv),
            StringComparer.OrdinalIgnoreCase);

        Assert.Equal(expected, BooleanExpressionEvaluator.Evaluate(expr, active));
    }

    [Theory]
    [InlineData("(dev and test")]
    [InlineData("dev and")]
    [InlineData("dev test")]
    [InlineData("'unterminated")]
    public void BooleanExpressionEvaluator_ThrowsOnInvalidSyntax(string expr)
    {
        var active = new HashSet<string>(["dev"], StringComparer.OrdinalIgnoreCase);
        Assert.Throws<ConfigurationException>(() => BooleanExpressionEvaluator.Evaluate(expr, active));
    }

    [Fact]
    public void ContextExpressionEvaluator_HandlesLiquibaseSemantics()
    {
        // Empty runtime contexts matches everything
        Assert.True(ContextExpressionEvaluator.Matches("prod and !dev", (string?)null));
        Assert.True(ContextExpressionEvaluator.Matches("prod and !dev", Array.Empty<string>()));

        // Empty changeset context always matches
        Assert.True(ContextExpressionEvaluator.Matches(null, "prod"));
        Assert.True(ContextExpressionEvaluator.Matches("", "prod"));

        // Filtered
        Assert.True(ContextExpressionEvaluator.Matches("dev or staging", "staging"));
        Assert.False(ContextExpressionEvaluator.Matches("dev and !legacy", "dev, legacy"));
    }

    [Fact]
    public void LabelExpressionEvaluator_HandlesLiquibaseSemantics()
    {
        // Empty runtime filter matches everything
        Assert.True(LabelExpressionEvaluator.Matches("v1.0, billing", null));

        // Unlabeled changesets match by default in Liquibase
        Assert.True(LabelExpressionEvaluator.Matches((string?)null, "v1.0 and !legacy"));
        Assert.False(LabelExpressionEvaluator.Matches((string?)null, "v1.0", matchUnlabeled: false));

        // Labeled changesets evaluated against runtime label filter
        Assert.True(LabelExpressionEvaluator.Matches("v1.0, billing", "v1.0 and !legacy"));
        Assert.False(LabelExpressionEvaluator.Matches("v1.0, legacy", "v1.0 and !legacy"));
        Assert.True(LabelExpressionEvaluator.Matches(["v2.0", "auth"], "billing or auth"));
    }

    [Theory]
    [InlineData(null, "sqlite", true)]
    [InlineData("all", "postgresql", true)]
    [InlineData("none", "postgresql", false)]
    [InlineData("postgresql, mysql", "postgres", true)]
    [InlineData("postgresql, mysql", "sqlite", false)]
    [InlineData("sqlserver", "mssql", true)]
    [InlineData("sqlite3", "sqlite", true)]
    [InlineData("!sqlite", "postgresql", true)]
    [InlineData("!sqlite", "sqlite", false)]
    [InlineData("all, !oracle", "postgresql", true)]
    [InlineData("all, !oracle", "oracle", false)]
    public void DbmsMatcher_MatchesAliasesAndNegations(string? expr, string target, bool expected)
    {
        Assert.Equal(expected, DbmsMatcher.Matches(expr, target));
    }

    [Fact]
    public void PropertySubstitutor_RespectsLayeredPrecedenceAndRecursion()
    {
        var sub = new PropertySubstitutor(
            cliProperties: new Dictionary<string, string> { ["k1"] = "cli" },
            envProperties: new Dictionary<string, string> { ["k1"] = "env", ["k2"] = "env" },
            defaultsProperties: new Dictionary<string, string> { ["k1"] = "def", ["k2"] = "def", ["k3"] = "def" },
            changeLogProperties: new Dictionary<string, string>
            {
                ["k1"] = "cl",
                ["k2"] = "cl",
                ["k3"] = "cl",
                ["k4"] = "cl",
                ["nested"] = "prefix_${k4}_suffix",
                ["cycleA"] = "${cycleB}",
                ["cycleB"] = "${cycleA}"
            });

        Assert.Equal("cli", sub.Substitute("${k1}"));
        Assert.Equal("env", sub.Substitute("${k2}"));
        Assert.Equal("def", sub.Substitute("${k3}"));
        Assert.Equal("cl", sub.Substitute("${k4}"));
        Assert.Equal("prefix_cl_suffix", sub.Substitute("${nested}"));
        Assert.Equal("keep ${unknown} intact", sub.Substitute("keep ${unknown} intact"));

        // Cycle terminates safely without stack overflow
        var cycleResult = sub.Substitute("${cycleA}");
        Assert.NotNull(cycleResult);

        Assert.True(sub.IsDefined("k1", "cli"));
        Assert.False(sub.IsDefined("k1", "env"));
        Assert.True(sub.IsDefined("nested", "prefix_cl_suffix"));
        Assert.False(sub.IsDefined("missing"));

        // Child scope isolation
        var child = sub.CreateChildScope();
        child.SetChangeLogProperty("localOnly", "123");
        Assert.True(child.IsDefined("localOnly", "123"));
        Assert.False(sub.IsDefined("localOnly"));

        // Sibling isolation & grandchild inheritance & overwrite semantics
        var sibling = sub.CreateChildScope();
        Assert.False(sibling.IsDefined("localOnly"));
        Assert.Equal("cl", sibling.Substitute("${k4}"));

        child.SetChangeLogProperty("k4", "shouldNotOverwrite", overwriteExisting: false);
        Assert.Equal("cl", child.Substitute("${k4}"));
        child.SetChangeLogProperty("k4", "overwritten", overwriteExisting: true);
        Assert.Equal("overwritten", child.Substitute("${k4}"));
        Assert.Equal("cl", sub.Substitute("${k4}"));

        var grandchild = child.CreateChildScope();
        Assert.Equal("overwritten", grandchild.Substitute("${k4}"));
        Assert.Equal("123", grandchild.Substitute("${localOnly}"));
        Assert.Equal("prefix_overwritten_suffix", grandchild.Substitute("${nested}"));

        // Inner placeholder resolved even when outer placeholder is unknown
        Assert.Equal("${foo_cl}", sub.Substitute("${foo_${k4}}"));
        Assert.Equal("${foo_overwritten}", grandchild.Substitute("${foo_${k4}}"));
        Assert.Equal("plain text", grandchild.Substitute("plain text"));
        Assert.Equal("${missing}", grandchild.Substitute("${missing}"));
        Assert.Equal("empty ${}", grandchild.Substitute("empty ${}"));
    }
}
