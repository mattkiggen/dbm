namespace DotSchema.Core.Expressions;

/// <summary>
/// Evaluates Liquibase changeset <c>context</c>/<c>contextFilter</c> expressions against runtime contexts.
/// </summary>
public static class ContextExpressionEvaluator
{
    public static bool Matches(string? changeSetContextExpression, IEnumerable<string>? runtimeContexts)
    {
        if (string.IsNullOrWhiteSpace(changeSetContextExpression) || runtimeContexts is null)
        {
            return true;
        }

        if (runtimeContexts is IReadOnlyCollection<string> { Count: 0 })
        {
            return true;
        }

        if (runtimeContexts is IReadOnlyList<string> list && list.Count == 1)
        {
            return Matches(changeSetContextExpression, list[0]);
        }

        var activeSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var ctx in runtimeContexts)
        {
            if (string.IsNullOrWhiteSpace(ctx))
            {
                continue;
            }

            if (ctx.IndexOf(',') < 0)
            {
                activeSet.Add(ctx.Trim());
            }
            else
            {
                var parts = BooleanExpressionEvaluator.ParseTermList(ctx);
                for (var i = 0; i < parts.Count; i++)
                {
                    activeSet.Add(parts[i]);
                }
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
        if (string.IsNullOrWhiteSpace(changeSetContextExpression) || string.IsNullOrWhiteSpace(runtimeContextsCsv))
        {
            return true;
        }

        var activeSet = BooleanExpressionEvaluator.GetCachedTermSet(runtimeContextsCsv);
        return activeSet is null || BooleanExpressionEvaluator.Evaluate(changeSetContextExpression, activeSet);
    }
}
