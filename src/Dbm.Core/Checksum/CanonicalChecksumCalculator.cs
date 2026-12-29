using System.Buffers;
using System.Security.Cryptography;
using System.Text;
using Dbm.Core.Changes;
using Dbm.Core.Model;

namespace Dbm.Core.Checksum;

/// <summary>
/// Deterministic MD5 checksum calculator emitting exact Liquibase v9 format (<c>9:&lt;32-hex&gt;</c>).
/// Matches Liquibase's <c>StringChangeLogSerializer</c>, <c>AbstractSQLChange.NormalizingStream</c>,
/// <c>CreateViewChange</c>, <c>CreateProcedureChange</c>, and <c>AbstractSqlVisitor</c> v9 rules.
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

        var changes = changeSet.Changes;
        var rules = changeSet.ModifySqlRules;
        var sb = new StringBuilder((changes.Count + rules.Count) * 36);

        for (var i = 0; i < changes.Count; i++)
        {
            sb.Append(ComputeChangeChecksum(changes[i])).Append(':');
        }

        for (var i = 0; i < rules.Count; i++)
        {
            sb.Append(ComputeModifySqlChecksum(rules[i])).Append(';');
        }

        var result = HashCanonical(sb.ToString());
        changeSet.CachedChecksum = result;
        return result;
    }

    public static string ComputeChangeChecksum(ChangeBase change)
    {
        ArgumentNullException.ThrowIfNull(change);

        if (change is SqlChange sqlChange)
        {
            return ComputeRawSqlChecksum(sqlChange.Sql);
        }

        if (change is CreateViewChange viewChange)
        {
            var writer = CanonicalWriter.Rent();
            try
            {
                viewChange.WriteCanonicalV9Object(writer);
                var objHash = HashCanonical(writer.ToString());
                var sqlHash = ComputeRawSqlChecksum(viewChange.SelectQuery ?? string.Empty);
                return HashCanonical(string.Concat(objHash, ":", sqlHash));
            }
            finally
            {
                CanonicalWriter.Return(writer);
            }
        }

        if (change is CreateProcedureChange procChange)
        {
            var writer = CanonicalWriter.Rent();
            try
            {
                procChange.WriteCanonicalV9Object(writer);
                var objHash = HashCanonical(writer.ToString());
                var sqlHash = ComputeRawSqlChecksum(procChange.ProcedureText ?? string.Empty);
                return HashCanonical(string.Concat(objHash, ":", sqlHash));
            }
            finally
            {
                CanonicalWriter.Return(writer);
            }
        }

        var stdWriter = CanonicalWriter.Rent();
        try
        {
            change.WriteCanonical(stdWriter);
            return HashCanonical(stdWriter.ToString());
        }
        finally
        {
            CanonicalWriter.Return(stdWriter);
        }
    }

    public static string ComputeModifySqlChecksum(ModifySqlRule rule)
    {
        ArgumentNullException.ThrowIfNull(rule);

        var writer = CanonicalWriter.Rent();
        try
        {
            rule.WriteCanonical(writer);
            return HashCanonical(writer.ToString());
        }
        finally
        {
            CanonicalWriter.Return(writer);
        }
    }

    /// <summary>
    /// Computes Liquibase v9 checksum matching <c>AbstractSQLChange.NormalizingStream</c>:
    /// strips ASCII whitespace bytes (' ', '\n', '\r', '\t') and computes lowercase MD5 prefixed with <c>9:</c>.
    /// </summary>
    public static string ComputeRawSqlChecksum(string sql)
    {
        ArgumentNullException.ThrowIfNull(sql);

        if (sql.Length == 0)
        {
            return HashUtf8([]);
        }

        var maxBytes = Encoding.UTF8.GetMaxByteCount(sql.Length);
        if (maxBytes <= StackAllocByteLimit)
        {
            Span<byte> raw = stackalloc byte[maxBytes];
            var rawLen = Encoding.UTF8.GetBytes(sql.AsSpan(), raw);
            Span<byte> stripped = stackalloc byte[rawLen];
            var strippedLen = StripAsciiWhitespace(raw[..rawLen], stripped);
            return HashUtf8(stripped[..strippedLen]);
        }

        var rentedRaw = ArrayPool<byte>.Shared.Rent(maxBytes);
        var rentedStripped = ArrayPool<byte>.Shared.Rent(maxBytes);
        try
        {
            var rawLen = Encoding.UTF8.GetBytes(sql.AsSpan(), rentedRaw);
            var strippedLen = StripAsciiWhitespace(rentedRaw.AsSpan(0, rawLen), rentedStripped);
            return HashUtf8(rentedStripped.AsSpan(0, strippedLen));
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(rentedRaw);
            ArrayPool<byte>.Shared.Return(rentedStripped);
        }
    }

    /// <summary>
    /// Matches Liquibase's <c>CheckSum.compute(String)</c>: standardize line endings to <c>\n</c>,
    /// remove Unicode replacement chars (<c>\uFFFD</c>), NFC-normalize non-ASCII strings,
    /// then compute lowercase UTF-8 MD5 prefixed with <c>9:</c>.
    /// </summary>
    public static string HashCanonical(string canonicalText)
    {
        ArgumentNullException.ThrowIfNull(canonicalText);

        var text = CanonicalWriter.NormalizeLineEndings(canonicalText);
        if (text.Contains('\uFFFD'))
        {
            text = text.Replace("\uFFFD", string.Empty, StringComparison.Ordinal);
        }

        if (!Ascii.IsValid(text))
        {
            text = text.Normalize(NormalizationForm.FormC);
        }

        var maxBytes = Encoding.UTF8.GetMaxByteCount(text.Length);
        if (maxBytes <= StackAllocByteLimit)
        {
            Span<byte> stackBuf = stackalloc byte[maxBytes];
            var written = Encoding.UTF8.GetBytes(text.AsSpan(), stackBuf);
            return HashUtf8(stackBuf[..written]);
        }

        var rented = ArrayPool<byte>.Shared.Rent(maxBytes);
        try
        {
            var written = Encoding.UTF8.GetBytes(text.AsSpan(), rented);
            return HashUtf8(rented.AsSpan(0, written));
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(rented);
        }
    }

    private static int StripAsciiWhitespace(ReadOnlySpan<byte> source, Span<byte> destination)
    {
        var outIdx = 0;
        for (var i = 0; i < source.Length; i++)
        {
            var b = source[i];
            if (b is (byte)' ' or (byte)'\n' or (byte)'\r' or (byte)'\t')
            {
                continue;
            }

            destination[outIdx++] = b;
        }

        return outIdx;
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
