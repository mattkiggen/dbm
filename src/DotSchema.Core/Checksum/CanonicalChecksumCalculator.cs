using System.Security.Cryptography;
using System.Text;
using DotSchema.Core.Changes;
using DotSchema.Core.Model;

namespace DotSchema.Core.Checksum;

/// <summary>
/// Deterministic MD5 checksum calculator emitting Liquibase v9 format (<c>9:&lt;32-hex&gt;</c>).
/// Uses zero reflection and is 100% Native AOT compatible.
/// </summary>
public static class CanonicalChecksumCalculator
{
    public const string CurrentVersionPrefix = "9:";

    public static string ComputeChangeSetChecksum(ChangeSet changeSet)
    {
        ArgumentNullException.ThrowIfNull(changeSet);

        var writer = new CanonicalWriter();
        writer.BeginObject("changeSet");
        writer.Field("changes", changeSet.Changes, static (w, change) => change.WriteCanonical(w));
        if (changeSet.ModifySqlRules.Count > 0)
        {
            writer.Field("modifySql", changeSet.ModifySqlRules, static (w, rule) => rule.WriteCanonical(w));
        }

        writer.EndObject();
        return HashCanonical(writer.ToString());
    }

    public static string ComputeChangeChecksum(ChangeBase change)
    {
        ArgumentNullException.ThrowIfNull(change);
        return HashCanonical(change.CanonicalSerialize());
    }

    public static string ComputeRawSqlChecksum(string sql)
    {
        ArgumentNullException.ThrowIfNull(sql);
        var normalized = CanonicalWriter.NormalizeSql(sql);
        return HashCanonical(normalized);
    }

    public static string HashCanonical(string canonicalText)
    {
        ArgumentNullException.ThrowIfNull(canonicalText);
        var bytes = Encoding.UTF8.GetBytes(canonicalText);
        var hash = MD5.HashData(bytes);
        return CurrentVersionPrefix + Convert.ToHexStringLower(hash);
    }
}
