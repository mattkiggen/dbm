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

        var labels = BooleanExpressionEvaluator.ParseTermList(changeSetLabels);
        if (labels.Count == 0)
        {
            return matchUnlabeled;
        }

        var labelSet = new HashSet<string>(labels, StringComparer.OrdinalIgnoreCase);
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

        var labelSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (changeSetLabels is not null)
        {
            foreach (var item in changeSetLabels)
            {
                foreach (var part in BooleanExpressionEvaluator.ParseTermList(item))
                {
                    labelSet.Add(part);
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
