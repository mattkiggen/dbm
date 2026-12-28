namespace DotSchema.Core.Expressions;

/// <summary>
/// Evaluates Liquibase changeset <c>context</c>/<c>contextFilter</c> expressions against runtime contexts.
/// </summary>
public static class ContextExpressionEvaluator
{
    public static bool Matches(string? changeSetContextExpression, IEnumerable<string>? runtimeContexts)
    {
        if (string.IsNullOrWhiteSpace(changeSetContextExpression))
        {
            return true;
        }

        if (runtimeContexts is null)
        {
            return true;
        }

        var activeSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var ctx in runtimeContexts)
        {
            foreach (var part in BooleanExpressionEvaluator.ParseTermList(ctx))
            {
                activeSet.Add(part);
            }
        }

        if (activeSet.Count == 0)
        {
            return true;
        }

        return BooleanExpressionEvaluator.Evaluate(changeSetContextExpression, activeSet);
    }

    public static bool Matches(string? changeSetContextExpression, string? runtimeContextsCsv)
    {
        if (string.IsNullOrWhiteSpace(runtimeContextsCsv))
        {
            return true;
        }

        return Matches(changeSetContextExpression, BooleanExpressionEvaluator.ParseTermList(runtimeContextsCsv));
    }
}
