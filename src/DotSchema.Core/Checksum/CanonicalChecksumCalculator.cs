using System.Buffers;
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
    private const int StackAllocByteLimit = 512;

    public static string ComputeChangeSetChecksum(ChangeSet changeSet)
    {
        ArgumentNullException.ThrowIfNull(changeSet);

        if (changeSet.CachedChecksum is { } cached)
        {
            return cached;
        }

        var writer = CanonicalWriter.Rent();
        try
        {
            writer.BeginObject("changeSet");
            writer.Field("changes", changeSet.Changes, static (w, change) => change.WriteCanonical(w));
            if (changeSet.ModifySqlRules.Count > 0)
            {
                writer.Field("modifySql", changeSet.ModifySqlRules, static (w, rule) => rule.WriteCanonical(w));
            }

            writer.EndObject();
            var result = HashUtf8(writer.WrittenSpan);
            changeSet.CachedChecksum = result;
            return result;
        }
        finally
        {
            CanonicalWriter.Return(writer);
        }
    }

    public static string ComputeChangeChecksum(ChangeBase change)
    {
        ArgumentNullException.ThrowIfNull(change);

        var writer = CanonicalWriter.Rent();
        try
        {
            change.WriteCanonical(writer);
            return HashUtf8(writer.WrittenSpan);
        }
        finally
        {
            CanonicalWriter.Return(writer);
        }
    }

    public static string ComputeRawSqlChecksum(string sql)
    {
        ArgumentNullException.ThrowIfNull(sql);

        var writer = CanonicalWriter.Rent();
        try
        {
            writer.WriteNormalizedSqlRaw(sql.AsSpan());
            return HashUtf8(writer.WrittenSpan);
        }
        finally
        {
            CanonicalWriter.Return(writer);
        }
    }

    public static string HashCanonical(string canonicalText)
    {
        ArgumentNullException.ThrowIfNull(canonicalText);

        var maxBytes = Encoding.UTF8.GetMaxByteCount(canonicalText.Length);
        if (maxBytes <= StackAllocByteLimit)
        {
            Span<byte> stackBuf = stackalloc byte[maxBytes];
            var written = Encoding.UTF8.GetBytes(canonicalText.AsSpan(), stackBuf);
            return HashUtf8(stackBuf[..written]);
        }

        var rented = ArrayPool<byte>.Shared.Rent(maxBytes);
        try
        {
            var written = Encoding.UTF8.GetBytes(canonicalText.AsSpan(), rented);
            return HashUtf8(rented.AsSpan(0, written));
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(rented);
        }
    }

    private static string HashUtf8(ReadOnlySpan<byte> utf8Bytes)
    {
        Span<byte> hash = stackalloc byte[MD5.HashSizeInBytes];
        MD5.TryHashData(utf8Bytes, hash, out _);

        Span<char> chars = stackalloc char[34];
        chars[0] = '9';
        chars[1] = ':';
        const string hex = "0123456789abcdef";
        for (var i = 0; i < MD5.HashSizeInBytes; i++)
        {
            var b = hash[i];
            chars[2 + (i * 2)] = hex[b >> 4];
            chars[3 + (i * 2)] = hex[b & 0xF];
        }

        return new string(chars);
    }
}
