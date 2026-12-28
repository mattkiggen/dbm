using System.Buffers;
using System.Collections.Frozen;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using DotSchema.Core.Abstractions;
using DotSchema.Core.Sql;
using DotSchema.Dialects.Urls;

namespace DotSchema.Dialects.Drivers;

/// <summary>
/// Offline database connection backed by a Liquibase-compatible CSV tracking file
/// (<c>offline:&lt;dbms&gt;?changeLogFile=...&amp;outputLiquibaseSql=all|data_only|none</c>).
/// </summary>
public sealed partial class OfflineDatabaseConnection : IDatabaseConnection
{
    private const int ColId = 0;
    private const int ColAuthor = 1;
    private const int ColFilename = 2;
    private const int ColDateExecuted = 3;
    private const int ColOrderExecuted = 4;
    private const int ColExecType = 5;
    private const int ColMd5Sum = 6;
    private const int ColDescription = 7;
    private const int ColComments = 8;
    private const int ColTag = 9;
    private const int ColLiquibase = 10;
    private const int ColContexts = 11;
    private const int ColLabels = 12;
    private const int ColDeploymentId = 13;
    private const int ColumnCount = 14;

    private static readonly string[] ChangeLogColumns =
    [
        "ID", "AUTHOR", "FILENAME", "DATEEXECUTED", "ORDEREXECUTED", "EXECTYPE",
        "MD5SUM", "DESCRIPTION", "COMMENTS", "TAG", "LIQUIBASE", "CONTEXTS", "LABELS", "DEPLOYMENT_ID"
    ];

    private static readonly FrozenDictionary<string, int> ColumnIndexes = BuildColumnIndexMap();
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);
    private static readonly SearchValues<char> CsvSpecialChars = SearchValues.Create(",\"\n\r");

    private readonly List<string?[]> _changeLogRows = [];
    private readonly List<string> _emittedSql = [];
    private StringBuilder? _csvBuffer;
    private bool _locked;
    private string? _lockedBy;
    private string? _lockGranted;
    private bool _isOpen;
    private bool _dirty;
    private int _maxOrderExecuted;

    public string DialectName { get; }
    public string ConnectionString { get; }
    public string ChangeLogCsvPath { get; }
    public string OutputLiquibaseSql { get; }
    public string? DatabaseProductName => $"Offline ({DialectName})";
    public string? DatabaseProductVersion => "1.0.0";
    public IReadOnlyList<string> EmittedSql => _emittedSql;

    public OfflineDatabaseConnection(string offlineUrl)
    {
        var parsed = JdbcUrlParser.Parse(offlineUrl);
        DialectName = parsed.DialectName;
        ConnectionString = offlineUrl;
        ChangeLogCsvPath = parsed.OfflineChangeLogFile ?? "databasechangelog.csv";
        OutputLiquibaseSql = parsed.OfflineOutputLiquibaseSql;
    }

    private static FrozenDictionary<string, int> BuildColumnIndexMap()
    {
        var map = new Dictionary<string, int>(ColumnCount, StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < ChangeLogColumns.Length; i++)
        {
            map[ChangeLogColumns[i]] = i;
        }

        return map.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);
    }

    [GeneratedRegex(@"LOCKED[""`\]]?\s*=\s*(1|TRUE)\b", RegexOptions.IgnoreCase)]
    private static partial Regex LockedTrueRegex();

    [GeneratedRegex(@"MAX\s*\(\s*[""`\[]?ORDEREXECUTED[""`\]]?\s*\)", RegexOptions.IgnoreCase)]
    private static partial Regex MaxOrderExecutedRegex();

    [GeneratedRegex(@"\(([^)]+)\)\s+VALUES\s*\((.+)\)", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex InsertValuesRegex();

    [GeneratedRegex(@"[""`\[]?MD5SUM[""`\]]?\s*=\s*NULL\b", RegexOptions.IgnoreCase)]
    private static partial Regex Md5SumNullRegex();

    public Task OpenAsync(CancellationToken ct = default)
    {
        if (!_isOpen)
        {
            LoadCsv();
            _isOpen = true;
        }

        return Task.CompletedTask;
    }

    public Task<IDatabaseTransaction> BeginTransactionAsync(CancellationToken ct = default) =>
        Task.FromResult<IDatabaseTransaction>(new OfflineTransaction(this));

    /// <summary>
    /// Flushes any pending in-memory changelog mutations to the backing CSV file.
    /// </summary>
    public void Flush()
    {
        if (!_dirty)
        {
            return;
        }

        SaveCsv();
        _dirty = false;
    }

    public Task<int> ExecuteNonQueryAsync(
        string sql,
        IReadOnlyList<SqlParameterValue>? parameters = null,
        IDatabaseTransaction? transaction = null,
        CancellationToken ct = default) =>
        Task.FromResult(ExecuteNonQueryCore(sql, parameters));

    public Task<int> ExecuteBatchNonQueryAsync(
        IReadOnlyList<SqlStatement> statements,
        IDatabaseTransaction? transaction = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(statements);
        var total = 0;
        for (var i = 0; i < statements.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var stmt = statements[i];
            total += ExecuteNonQueryCore(stmt.Sql, stmt.Parameters);
        }

        return Task.FromResult(total);
    }

    public Task<int> ExecuteParameterizedBatchAsync(
        string sql,
        IReadOnlyList<IReadOnlyList<SqlParameterValue>> parameterSets,
        IDatabaseTransaction? transaction = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(sql);
        ArgumentNullException.ThrowIfNull(parameterSets);
        var total = 0;
        for (var i = 0; i < parameterSets.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            total += ExecuteNonQueryCore(sql, parameterSets[i]);
        }

        return Task.FromResult(total);
    }

    private int ExecuteNonQueryCore(string sql, IReadOnlyList<SqlParameterValue>? parameters)
    {
        var trimmed = sql.Trim();
        var span = trimmed.AsSpan();

        // Intercept DATABASECHANGELOGLOCK operations (check before DATABASECHANGELOG).
        if (span.Contains("DATABASECHANGELOGLOCK", StringComparison.OrdinalIgnoreCase))
        {
            if (OutputLiquibaseSql == "all")
            {
                _emittedSql.Add(trimmed);
            }

            if (span.StartsWith("UPDATE", StringComparison.OrdinalIgnoreCase))
            {
                if (LockedTrueRegex().IsMatch(trimmed))
                {
                    _locked = true;
                    _lockedBy = GetParamString(parameters, "lockedBy") ?? "offline";
                    _lockGranted = DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture);
                }
                else
                {
                    _locked = false;
                    _lockedBy = null;
                    _lockGranted = null;
                }
            }

            return 1;
        }

        // Intercept DATABASECHANGELOG operations.
        if (span.Contains("DATABASECHANGELOG", StringComparison.OrdinalIgnoreCase))
        {
            if (OutputLiquibaseSql is "all" or "data_only")
            {
                if (!span.StartsWith("CREATE TABLE", StringComparison.OrdinalIgnoreCase) || OutputLiquibaseSql == "all")
                {
                    _emittedSql.Add(trimmed);
                }
            }

            if (span.StartsWith("INSERT", StringComparison.OrdinalIgnoreCase))
            {
                RecordInsert(trimmed, parameters);
                _dirty = true;
                return 1;
            }

            if (span.StartsWith("UPDATE", StringComparison.OrdinalIgnoreCase))
            {
                ApplyUpdate(trimmed, parameters);
                _dirty = true;
                return 1;
            }

            if (span.StartsWith("DELETE", StringComparison.OrdinalIgnoreCase))
            {
                ApplyDelete(trimmed, parameters);
                _dirty = true;
                return 1;
            }

            return 0;
        }

        // Regular DDL / DML SQL is captured into the emitted script.
        _emittedSql.Add(trimmed);
        return 0;
    }

    public Task<object?> ExecuteScalarAsync(
        string sql,
        IReadOnlyList<SqlParameterValue>? parameters = null,
        IDatabaseTransaction? transaction = null,
        CancellationToken ct = default)
    {
        var span = sql.AsSpan().Trim();
        if (span.Contains("INFORMATION_SCHEMA.TABLES", StringComparison.OrdinalIgnoreCase) ||
            span.Contains("SQLITE_MASTER", StringComparison.OrdinalIgnoreCase))
        {
            var requestedTable = GetParamString(parameters, "tbl")
                ?? GetParamString(parameters, "name")
                ?? GetParamString(parameters, "tableName");
            if (string.Equals(requestedTable, "DATABASECHANGELOGLOCK", StringComparison.OrdinalIgnoreCase))
            {
                return Task.FromResult<object?>(1L);
            }

            if (string.Equals(requestedTable, "DATABASECHANGELOG", StringComparison.OrdinalIgnoreCase))
            {
                var exists = _changeLogRows.Count > 0 || File.Exists(ChangeLogCsvPath);
                return Task.FromResult<object?>(exists ? 1L : 0L);
            }
        }

        if (span.Contains("DATABASECHANGELOGLOCK", StringComparison.OrdinalIgnoreCase) &&
            span.Contains("COUNT(", StringComparison.OrdinalIgnoreCase))
        {
            return Task.FromResult<object?>(1L);
        }

        if (span.Contains("DATABASECHANGELOG", StringComparison.OrdinalIgnoreCase))
        {
            if (MaxOrderExecutedRegex().IsMatch(sql))
            {
                return Task.FromResult<object?>(_maxOrderExecuted);
            }

            if (span.Contains("COUNT(", StringComparison.OrdinalIgnoreCase))
            {
                if (span.Contains("TAG", StringComparison.OrdinalIgnoreCase))
                {
                    var tag = GetParamString(parameters, "tag") ?? ExtractQuotedCondition(span, "TAG");
                    long count = 0;
                    if (tag is not null)
                    {
                        for (var i = 0; i < _changeLogRows.Count; i++)
                        {
                            if (string.Equals(_changeLogRows[i][ColTag], tag, StringComparison.Ordinal))
                            {
                                count++;
                            }
                        }
                    }

                    return Task.FromResult<object?>(count);
                }

                return Task.FromResult<object?>((long)_changeLogRows.Count);
            }
        }

        return Task.FromResult<object?>(null);
    }

    public Task<QueryResult> ExecuteQueryAsync(
        string sql,
        IReadOnlyList<SqlParameterValue>? parameters = null,
        IDatabaseTransaction? transaction = null,
        CancellationToken ct = default)
    {
        var span = sql.AsSpan().Trim();
        if (span.Contains("DATABASECHANGELOGLOCK", StringComparison.OrdinalIgnoreCase))
        {
            var lockCols = new[] { "ID", "LOCKED", "LOCKGRANTED", "LOCKEDBY" };
            var lockRow = new object?[] { 1, _locked, _lockGranted, _lockedBy };
            return Task.FromResult(new QueryResult(lockCols, [lockRow]));
        }

        if (span.Contains("DATABASECHANGELOG", StringComparison.OrdinalIgnoreCase))
        {
            var rows = new IReadOnlyList<object?>[_changeLogRows.Count];
            for (var i = 0; i < _changeLogRows.Count; i++)
            {
                rows[i] = _changeLogRows[i];
            }

            return Task.FromResult(new QueryResult(ChangeLogColumns, rows));
        }

        return Task.FromResult(QueryResult.Empty);
    }

    private void RecordInsert(string sql, IReadOnlyList<SqlParameterValue>? parameters)
    {
        var row = new string?[ColumnCount];

        var m = InsertValuesRegex().Match(sql);
        if (m.Success)
        {
            var colGroup = m.Groups[1].ValueSpan;
            var valGroup = m.Groups[2].Value;
            var vals = SplitSqlValues(valGroup);

            var colPos = 0;
            var valIdx = 0;
            while (colPos <= colGroup.Length && valIdx < vals.Count)
            {
                var nextComma = colGroup[colPos..].IndexOf(',');
                ReadOnlySpan<char> rawCol;
                if (nextComma < 0)
                {
                    rawCol = colGroup[colPos..];
                    colPos = colGroup.Length + 1;
                }
                else
                {
                    rawCol = colGroup.Slice(colPos, nextComma);
                    colPos += nextComma + 1;
                }

                var colName = rawCol.Trim().Trim("\"`[]");
                if (TryGetColumnIndex(colName, out var colIdx))
                {
                    var v = vals[valIdx].AsSpan().Trim();
                    if (v.Length > 0 && (v[0] is '@' or ':' or '$') && parameters is { Count: > 0 })
                    {
                        var pName = v.TrimStart("@:$");
                        row[colIdx] = GetParamString(parameters, pName);
                    }
                    else if (v.Length == 1 && v[0] == '?' && parameters is { Count: > 0 } && valIdx < parameters.Count)
                    {
                        var pv = parameters[valIdx].Value;
                        row[colIdx] = pv is null || pv == DBNull.Value
                            ? null
                            : Convert.ToString(pv, CultureInfo.InvariantCulture);
                    }
                    else if (v.Equals("NULL", StringComparison.OrdinalIgnoreCase))
                    {
                        row[colIdx] = null;
                    }
                    else
                    {
                        var unquoted = v.Trim('\'');
                        row[colIdx] = unquoted.IndexOf("''", StringComparison.Ordinal) >= 0
                            ? unquoted.ToString().Replace("''", "'", StringComparison.Ordinal)
                            : unquoted.ToString();
                    }
                }

                valIdx++;
            }
        }
        else if (parameters is { Count: > 0 })
        {
            for (var i = 0; i < parameters.Count; i++)
            {
                var p = parameters[i];
                var key = p.Name.AsSpan().TrimStart("@:$");
                if (TryGetColumnIndex(key, out var colIdx))
                {
                    row[colIdx] = p.Value is null || p.Value == DBNull.Value
                        ? null
                        : Convert.ToString(p.Value, CultureInfo.InvariantCulture);
                }
            }
        }

        if (row[ColOrderExecuted] is null)
        {
            var nextOrder = _maxOrderExecuted + 1;
            row[ColOrderExecuted] = nextOrder.ToString(CultureInfo.InvariantCulture);
            _maxOrderExecuted = nextOrder;
        }
        else if (int.TryParse(row[ColOrderExecuted], NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedOrder) &&
                 parsedOrder > _maxOrderExecuted)
        {
            _maxOrderExecuted = parsedOrder;
        }

        _changeLogRows.Add(row);
    }

    private static bool TryGetColumnIndex(ReadOnlySpan<char> colName, out int index)
    {
        var lookup = ColumnIndexes.GetAlternateLookup<ReadOnlySpan<char>>();
        return lookup.TryGetValue(colName, out index);
    }

    private void ApplyUpdate(string sql, IReadOnlyList<SqlParameterValue>? parameters)
    {
        if (Md5SumNullRegex().IsMatch(sql))
        {
            for (var i = 0; i < _changeLogRows.Count; i++)
            {
                _changeLogRows[i][ColMd5Sum] = null;
            }

            return;
        }

        SplitSetAndWhere(sql.AsSpan(), out var setClause, out var whereClause);
        var id = GetParamString(parameters, "id") ?? ExtractQuotedCondition(whereClause, "ID");
        var author = GetParamString(parameters, "author") ?? ExtractQuotedCondition(whereClause, "AUTHOR");
        var filename = GetParamString(parameters, "filename") ?? ExtractQuotedCondition(whereClause, "FILENAME");
        var tag = GetParamString(parameters, "tag") ?? ExtractQuotedCondition(setClause, "TAG");
        var md5 = GetParamString(parameters, "md5sum") ?? ExtractQuotedCondition(setClause, "MD5SUM");

        for (var i = 0; i < _changeLogRows.Count; i++)
        {
            var r = _changeLogRows[i];
            var matches = (id is null || string.Equals(r[ColId], id, StringComparison.Ordinal)) &&
                          (author is null || string.Equals(r[ColAuthor], author, StringComparison.Ordinal)) &&
                          (filename is null || string.Equals(r[ColFilename], filename, StringComparison.Ordinal));
            if (!matches)
            {
                continue;
            }

            if (tag is not null)
            {
                r[ColTag] = tag;
            }

            if (md5 is not null)
            {
                r[ColMd5Sum] = md5;
            }
        }
    }

    private void ApplyDelete(string sql, IReadOnlyList<SqlParameterValue>? parameters)
    {
        var span = sql.AsSpan();
        var whereIdx = FindTopLevelKeyword(span, "WHERE");
        var whereClause = whereIdx >= 0 ? span[(whereIdx + "WHERE".Length)..] : ReadOnlySpan<char>.Empty;
        var id = GetParamString(parameters, "id") ?? ExtractQuotedCondition(whereClause, "ID");
        var author = GetParamString(parameters, "author") ?? ExtractQuotedCondition(whereClause, "AUTHOR");
        var filename = GetParamString(parameters, "filename") ?? ExtractQuotedCondition(whereClause, "FILENAME");

        if (id is null && author is null && filename is null)
        {
            _changeLogRows.Clear();
            _maxOrderExecuted = 0;
            return;
        }

        _changeLogRows.RemoveAll(r =>
            (id is null || string.Equals(r[ColId], id, StringComparison.Ordinal)) &&
            (author is null || string.Equals(r[ColAuthor], author, StringComparison.Ordinal)) &&
            (filename is null || string.Equals(r[ColFilename], filename, StringComparison.Ordinal)));

        RecomputeMaxOrderExecuted();
    }

    private void RecomputeMaxOrderExecuted()
    {
        var max = 0;
        for (var i = 0; i < _changeLogRows.Count; i++)
        {
            if (int.TryParse(_changeLogRows[i][ColOrderExecuted], NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) && n > max)
            {
                max = n;
            }
        }

        _maxOrderExecuted = max;
    }

    private void LoadCsv()
    {
        _changeLogRows.Clear();
        _maxOrderExecuted = 0;
        _dirty = false;

        if (!File.Exists(ChangeLogCsvPath))
        {
            return;
        }

        using var reader = new StreamReader(ChangeLogCsvPath, Utf8NoBom, detectEncodingFromByteOrderMarks: true);
        var headerLine = reader.ReadLine();
        if (headerLine is null)
        {
            return;
        }

        var headers = ParseCsvLine(headerLine);
        var headerToCol = new int[headers.Count];
        for (var c = 0; c < headers.Count; c++)
        {
            headerToCol[c] = TryGetColumnIndex(headers[c].AsSpan(), out var idx) ? idx : -1;
        }

        string? line;
        while ((line = reader.ReadLine()) is not null)
        {
            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }

            var fields = ParseCsvLine(line);
            var row = new string?[ColumnCount];
            var limit = Math.Min(headerToCol.Length, fields.Count);
            for (var c = 0; c < limit; c++)
            {
                var colIdx = headerToCol[c];
                if (colIdx >= 0 && fields[c].Length > 0)
                {
                    row[colIdx] = fields[c];
                }
            }

            if (int.TryParse(row[ColOrderExecuted], NumberStyles.Integer, CultureInfo.InvariantCulture, out var order) &&
                order > _maxOrderExecuted)
            {
                _maxOrderExecuted = order;
            }

            _changeLogRows.Add(row);
        }
    }

    private void SaveCsv()
    {
        var dir = Path.GetDirectoryName(ChangeLogCsvPath);
        if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
        {
            Directory.CreateDirectory(dir);
        }

        var estimatedCapacity = Math.Max(256, (_changeLogRows.Count + 1) * 160);
        var sb = _csvBuffer ??= new StringBuilder(estimatedCapacity);
        sb.Clear();
        if (sb.Capacity < estimatedCapacity)
        {
            sb.EnsureCapacity(estimatedCapacity);
        }

        AppendCsvRow(sb, ChangeLogColumns);
        for (var r = 0; r < _changeLogRows.Count; r++)
        {
            AppendCsvRow(sb, _changeLogRows[r]);
        }

        File.WriteAllText(ChangeLogCsvPath, sb.ToString(), Utf8NoBom);
        if (sb.Capacity > 1024 * 1024)
        {
            _csvBuffer = null;
        }
    }

    private static void AppendCsvRow(StringBuilder sb, IReadOnlyList<string?> values)
    {
        for (var i = 0; i < values.Count; i++)
        {
            if (i > 0)
            {
                sb.Append(',');
            }

            var value = values[i];
            if (string.IsNullOrEmpty(value))
            {
                continue;
            }

            if (value.AsSpan().IndexOfAny(CsvSpecialChars) >= 0)
            {
                sb.Append('"');
                var start = 0;
                while (start < value.Length)
                {
                    var q = value.IndexOf('"', start);
                    if (q < 0)
                    {
                        sb.Append(value, start, value.Length - start);
                        break;
                    }

                    if (q > start)
                    {
                        sb.Append(value, start, q - start);
                    }

                    sb.Append("\"\"");
                    start = q + 1;
                }

                sb.Append('"');
            }
            else
            {
                sb.Append(value);
            }
        }

        sb.AppendLine();
    }

    private static List<string> ParseCsvLine(string line)
    {
        var result = new List<string>(ColumnCount);
        var sb = new StringBuilder();
        var inQuotes = false;

        for (var i = 0; i < line.Length; i++)
        {
            var c = line[i];
            if (inQuotes)
            {
                if (c == '"')
                {
                    if (i + 1 < line.Length && line[i + 1] == '"')
                    {
                        sb.Append('"');
                        i++;
                    }
                    else
                    {
                        inQuotes = false;
                    }
                }
                else
                {
                    sb.Append(c);
                }
            }
            else if (c == '"')
            {
                inQuotes = true;
            }
            else if (c == ',')
            {
                result.Add(sb.ToString());
                sb.Clear();
            }
            else
            {
                sb.Append(c);
            }
        }

        result.Add(sb.ToString());
        return result;
    }

    private static List<string> SplitSqlValues(string valuesExpr)
    {
        var result = new List<string>(ColumnCount);
        var sb = new StringBuilder();
        var inQuote = false;
        var parenDepth = 0;
        for (var i = 0; i < valuesExpr.Length; i++)
        {
            var c = valuesExpr[i];
            if (c == '\'')
            {
                sb.Append(c);
                if (inQuote && i + 1 < valuesExpr.Length && valuesExpr[i + 1] == '\'')
                {
                    sb.Append('\'');
                    i++;
                }
                else
                {
                    inQuote = !inQuote;
                }
            }
            else if (!inQuote && c == '(')
            {
                parenDepth++;
                sb.Append(c);
            }
            else if (!inQuote && c == ')' && parenDepth > 0)
            {
                parenDepth--;
                sb.Append(c);
            }
            else if (c == ',' && !inQuote && parenDepth == 0)
            {
                result.Add(sb.ToString());
                sb.Clear();
            }
            else
            {
                sb.Append(c);
            }
        }

        if (sb.Length > 0)
        {
            result.Add(sb.ToString());
        }

        return result;
    }

    private static string? GetParamString(IReadOnlyList<SqlParameterValue>? parameters, ReadOnlySpan<char> name)
    {
        if (parameters is null)
        {
            return null;
        }

        for (var i = 0; i < parameters.Count; i++)
        {
            var p = parameters[i];
            var clean = p.Name.AsSpan().TrimStart("@:$");
            if (clean.Equals(name, StringComparison.OrdinalIgnoreCase))
            {
                return p.Value is null || p.Value == DBNull.Value
                    ? null
                    : Convert.ToString(p.Value, CultureInfo.InvariantCulture);
            }
        }

        return null;
    }

    private static void SplitSetAndWhere(
        ReadOnlySpan<char> sql,
        out ReadOnlySpan<char> setClause,
        out ReadOnlySpan<char> whereClause)
    {
        var setIdx = FindTopLevelKeyword(sql, "SET");
        var whereIdx = FindTopLevelKeyword(sql, "WHERE");
        var setStart = setIdx >= 0 ? setIdx + "SET".Length : 0;
        var setEnd = whereIdx >= 0 ? whereIdx : sql.Length;
        setClause = setStart <= setEnd ? sql[setStart..setEnd] : ReadOnlySpan<char>.Empty;
        whereClause = whereIdx >= 0 ? sql[(whereIdx + "WHERE".Length)..] : ReadOnlySpan<char>.Empty;
    }

    private static int FindTopLevelKeyword(ReadOnlySpan<char> sql, ReadOnlySpan<char> keyword)
    {
        var inSingle = false;
        var inDouble = false;
        var inBacktick = false;
        for (var i = 0; i < sql.Length; i++)
        {
            var c = sql[i];
            if (inSingle)
            {
                if (c == '\'' && i + 1 < sql.Length && sql[i + 1] == '\'') i++;
                else if (c == '\'') inSingle = false;
                continue;
            }

            if (inDouble)
            {
                if (c == '"' && i + 1 < sql.Length && sql[i + 1] == '"') i++;
                else if (c == '"') inDouble = false;
                continue;
            }

            if (inBacktick)
            {
                if (c == '`' && i + 1 < sql.Length && sql[i + 1] == '`') i++;
                else if (c == '`') inBacktick = false;
                continue;
            }

            if (c == '\'') { inSingle = true; continue; }
            if (c == '"') { inDouble = true; continue; }
            if (c == '`') { inBacktick = true; continue; }

            if (i + keyword.Length <= sql.Length &&
                sql.Slice(i, keyword.Length).Equals(keyword, StringComparison.OrdinalIgnoreCase))
            {
                var beforeOk = i == 0 || (!char.IsLetterOrDigit(sql[i - 1]) && sql[i - 1] != '_');
                var afterIdx = i + keyword.Length;
                var afterOk = afterIdx >= sql.Length || (!char.IsLetterOrDigit(sql[afterIdx]) && sql[afterIdx] != '_');
                if (beforeOk && afterOk)
                {
                    return i;
                }
            }
        }

        return -1;
    }

    private static string? ExtractQuotedCondition(ReadOnlySpan<char> sql, ReadOnlySpan<char> columnName)
    {
        if (sql.IsEmpty)
        {
            return null;
        }

        var pos = 0;
        while (pos < sql.Length)
        {
            var rel = sql[pos..].IndexOf(columnName, StringComparison.OrdinalIgnoreCase);
            if (rel < 0)
            {
                return null;
            }

            var start = pos + rel;
            var end = start + columnName.Length;
            pos = end;

            // Optional opening quote before column name, preceded by start or non-ident char.
            var beforeIdx = start - 1;
            if (beforeIdx >= 0 && sql[beforeIdx] is '"' or '`' or '[')
            {
                beforeIdx--;
            }

            if (beforeIdx >= 0 && (char.IsAsciiLetterOrDigit(sql[beforeIdx]) || sql[beforeIdx] == '_'))
            {
                continue;
            }

            // Optional closing quote after column name.
            var afterIdx = end;
            if (afterIdx < sql.Length && sql[afterIdx] is '"' or '`' or ']')
            {
                afterIdx++;
            }

            while (afterIdx < sql.Length && char.IsWhiteSpace(sql[afterIdx]))
            {
                afterIdx++;
            }

            if (afterIdx >= sql.Length || sql[afterIdx] != '=')
            {
                continue;
            }

            afterIdx++;
            while (afterIdx < sql.Length && char.IsWhiteSpace(sql[afterIdx]))
            {
                afterIdx++;
            }

            if (afterIdx >= sql.Length || sql[afterIdx] != '\'')
            {
                continue;
            }

            var valStart = afterIdx + 1;
            var cur = valStart;
            var hasEscapedQuote = false;
            while (cur < sql.Length)
            {
                if (sql[cur] == '\'')
                {
                    if (cur + 1 < sql.Length && sql[cur + 1] == '\'')
                    {
                        hasEscapedQuote = true;
                        cur += 2;
                        continue;
                    }

                    var rawVal = sql[valStart..cur];
                    return hasEscapedQuote
                        ? rawVal.ToString().Replace("''", "'", StringComparison.Ordinal)
                        : rawVal.ToString();
                }

                cur++;
            }

            return null;
        }

        return null;
    }

    public void Dispose()
    {
        Flush();
        _isOpen = false;
    }

    public ValueTask DisposeAsync()
    {
        Flush();
        _isOpen = false;
        return ValueTask.CompletedTask;
    }

    private sealed class OfflineTransaction(OfflineDatabaseConnection owner) : IDatabaseTransaction
    {
        public Task CommitAsync(CancellationToken ct = default)
        {
            owner.Flush();
            return Task.CompletedTask;
        }

        public Task RollbackAsync(CancellationToken ct = default) => Task.CompletedTask;
        public void Dispose() { }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}

public sealed class OfflineDatabaseDriver : IDatabaseDriver
{
    public string DialectName => "offline";

    public bool CanHandle(string connectionString) =>
        !string.IsNullOrWhiteSpace(connectionString) &&
        connectionString.TrimStart().StartsWith("offline:", StringComparison.OrdinalIgnoreCase);

    public IDatabaseConnection CreateConnection(string connectionString) =>
        new OfflineDatabaseConnection(connectionString);
}
