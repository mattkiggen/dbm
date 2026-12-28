namespace DotSchema.Core.Expressions;

/// <summary>
/// Evaluates a runtime Liquibase <c>labelFilter</c> expression against a changeset's declared labels.
/// </summary>
public static class LabelExpressionEvaluator
{
    public static bool Matches(
        string? changeSetLabels,
        string? runtimeLabelFilter,
        bool matchUnlabeled = true)
    {
        if (string.IsNullOrWhiteSpace(runtimeLabelFilter))
        {
            return true;
        }

        var labelSet = BooleanExpressionEvaluator.GetCachedTermSet(changeSetLabels);
        if (labelSet is null)
        {
            return matchUnlabeled;
        }

        return BooleanExpressionEvaluator.Evaluate(runtimeLabelFilter, labelSet);
    }

    public static bool Matches(
        IEnumerable<string>? changeSetLabels,
        string? runtimeLabelFilter,
        bool matchUnlabeled = true)
    {
        if (string.IsNullOrWhiteSpace(runtimeLabelFilter))
        {
            return true;
        }

        if (changeSetLabels is null || changeSetLabels is IReadOnlyCollection<string> { Count: 0 })
        {
            return matchUnlabeled;
        }

        if (changeSetLabels is IReadOnlyList<string> list && list.Count == 1)
        {
            return Matches(list[0], runtimeLabelFilter, matchUnlabeled);
        }

        var labelSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in changeSetLabels)
        {
            if (string.IsNullOrWhiteSpace(item))
            {
                continue;
            }

            if (item.IndexOf(',') < 0)
            {
                labelSet.Add(item.Trim());
            }
            else
            {
                var parts = BooleanExpressionEvaluator.ParseTermList(item);
                for (var i = 0; i < parts.Count; i++)
                {
                    labelSet.Add(parts[i]);
                }
            }
        }

        if (labelSet.Count == 0)
        {
            return matchUnlabeled;
        }

        return BooleanExpressionEvaluator.Evaluate(runtimeLabelFilter, labelSet);
    }
}
