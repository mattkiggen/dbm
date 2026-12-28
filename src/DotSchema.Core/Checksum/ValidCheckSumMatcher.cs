namespace DotSchema.Core.Checksum;

/// <summary>
/// Evaluates whether a computed changeset checksum matches the stored database checksum
/// or any declared <c>validCheckSum</c> entries (<c>ANY</c>, <c>*</c>, or exact checksum strings).
/// </summary>
public static class ValidCheckSumMatcher
{
    public static bool IsValid(
        string computedChecksum,
        string? storedChecksum,
        IReadOnlyList<string>? validCheckSums = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(computedChecksum);

        // If the stored checksum was cleared (NULL / empty in DATABASECHANGELOG), validation passes
        // and the engine will backfill the newly computed checksum.
        if (string.IsNullOrWhiteSpace(storedChecksum))
        {
            return true;
        }

        if (AreEqualChecksums(computedChecksum, storedChecksum))
        {
            return true;
        }

        if (validCheckSums is null || validCheckSums.Count == 0)
        {
            return false;
        }

        foreach (var candidate in validCheckSums)
        {
            if (string.IsNullOrWhiteSpace(candidate))
            {
                continue;
            }

            var trimmed = candidate.Trim();
            if (trimmed.Equals("ANY", StringComparison.OrdinalIgnoreCase) ||
                trimmed.Equals("*", StringComparison.Ordinal))
            {
                return true;
            }

            if (AreEqualChecksums(trimmed, computedChecksum) ||
                AreEqualChecksums(trimmed, storedChecksum))
            {
                return true;
            }
        }

        return false;
    }

    private static bool AreEqualChecksums(string a, string b)
    {
        return string.Equals(a.Trim(), b.Trim(), StringComparison.OrdinalIgnoreCase);
    }
}
