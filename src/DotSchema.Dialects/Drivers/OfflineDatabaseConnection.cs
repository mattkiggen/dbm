using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using DotSchema.Core.Abstractions;
using DotSchema.Core.Sql;
using DotSchema.Dialects.Sql;
using DotSchema.Dialects.Urls;

namespace DotSchema.Dialects.Drivers;

/// <summary>
/// Offline database connection backed by a Liquibase-compatible CSV tracking file
/// (<c>offline:&lt;dbms&gt;?changeLogFile=...&amp;outputLiquibaseSql=all|data_only|none</c>).
/// </summary>
public sealed class OfflineDatabaseConnection : IDatabaseConnection
{
    private static readonly string[] ChangeLogColumns =
    [
        "ID", "AUTHOR", "FILENAME", "DATEEXECUTED", "ORDEREXECUTED", "EXECTYPE",
        "MD5SUM", "DESCRIPTION", "COMMENTS", "TAG", "LIQUIBASE", "CONTEXTS", "LABELS", "DEPLOYMENT_ID"
    ];

    private readonly List<Dictionary<string, string?>> _changeLogRows = [];
    private readonly List<string> _emittedSql = [];
    private bool _locked;
    private string? _lockedBy;
    private string? _lockGranted;
    private bool _isOpen;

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
        Task.FromResult<IDatabaseTransaction>(new OfflineTransaction());

    public Task<int> ExecuteNonQueryAsync(
        string sql,
        IReadOnlyList<SqlParameterValue>? parameters = null,
        IDatabaseTransaction? transaction = null,
        CancellationToken ct = default)
    {
        var trimmed = sql.Trim();
        var upper = trimmed.ToUpperInvariant();

        // Intercept DATABASECHANGELOGLOCK operations
        if (upper.Contains("DATABASECHANGELOGLOCK", StringComparison.Ordinal))
        {
            if (OutputLiquibaseSql == "all")
            {
                _emittedSql.Add(trimmed);
            }

            if (upper.StartsWith("UPDATE", StringComparison.Ordinal))
            {
                if (Regex.IsMatch(upper, @"LOCKED[""`\]]?\s*=\s*(1|TRUE)\b", RegexOptions.None, TimeSpan.FromSeconds(1)))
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

            return Task.FromResult(1);
        }

        // Intercept DATABASECHANGELOG operations
        if (upper.Contains("DATABASECHANGELOG", StringComparison.Ordinal))
        {
            if (OutputLiquibaseSql is "all" or "data_only")
            {
                if (!upper.StartsWith("CREATE TABLE", StringComparison.Ordinal) || OutputLiquibaseSql == "all")
                {
                    _emittedSql.Add(trimmed);
                }
            }

            if (upper.StartsWith("INSERT", StringComparison.Ordinal))
            {
                RecordInsert(trimmed, parameters);
                SaveCsv();
                return Task.FromResult(1);
            }

            if (upper.StartsWith("UPDATE", StringComparison.Ordinal))
            {
                ApplyUpdate(trimmed, parameters);
                SaveCsv();
                return Task.FromResult(1);
            }

            if (upper.StartsWith("DELETE", StringComparison.Ordinal))
            {
                ApplyDelete(trimmed, parameters);
                SaveCsv();
                return Task.FromResult(1);
            }

            return Task.FromResult(0);
        }

        // Regular DDL / DML SQL is captured into the emitted script.
        _emittedSql.Add(trimmed);
        return Task.FromResult(0);
    }

    public Task<object?> ExecuteScalarAsync(
        string sql,
        IReadOnlyList<SqlParameterValue>? parameters = null,
        IDatabaseTransaction? transaction = null,
        CancellationToken ct = default)
    {
        var upper = sql.Trim().ToUpperInvariant();
        if (upper.Contains("INFORMATION_SCHEMA.TABLES", StringComparison.Ordinal) ||
            upper.Contains("SQLITE_MASTER", StringComparison.Ordinal))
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

        if (upper.Contains("DATABASECHANGELOGLOCK", StringComparison.Ordinal) && upper.Contains("COUNT(", StringComparison.Ordinal))
        {
            return Task.FromResult<object?>(1L);
        }

        if (upper.Contains("DATABASECHANGELOG", StringComparison.Ordinal))
        {
            if (Regex.IsMatch(upper, @"MAX\s*\(\s*[""`\[]?ORDEREXECUTED[""`\]]?\s*\)", RegexOptions.None, TimeSpan.FromSeconds(1)))
            {
                var max = _changeLogRows
                    .Select(r => int.TryParse(r.GetValueOrDefault("ORDEREXECUTED"), out var n) ? n : 0)
                    .DefaultIfEmpty(0)
                    .Max();
                return Task.FromResult<object?>(max);
            }

            if (upper.Contains("COUNT(", StringComparison.Ordinal))
            {
                if (upper.Contains("TAG", StringComparison.Ordinal))
                {
                    var tag = GetParamString(parameters, "tag") ?? ExtractQuotedCondition(sql, "TAG");
                    var count = tag is null ? 0L : _changeLogRows.Count(r => string.Equals(r.GetValueOrDefault("TAG"), tag, StringComparison.Ordinal));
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
        var upper = sql.Trim().ToUpperInvariant();
        if (upper.Contains("DATABASECHANGELOGLOCK", StringComparison.Ordinal))
        {
            var lockCols = new[] { "ID", "LOCKED", "LOCKGRANTED", "LOCKEDBY" };
            var lockRow = new object?[] { 1, _locked, _lockGranted, _lockedBy };
            return Task.FromResult(new QueryResult(lockCols, [lockRow]));
        }

        if (upper.Contains("DATABASECHANGELOG", StringComparison.Ordinal))
        {
            var rows = new List<IReadOnlyList<object?>>(_changeLogRows.Count);
            foreach (var dict in _changeLogRows)
            {
                var row = new object?[ChangeLogColumns.Length];
                for (var i = 0; i < ChangeLogColumns.Length; i++)
                {
                    row[i] = dict.GetValueOrDefault(ChangeLogColumns[i]);
                }

                rows.Add(row);
            }

            return Task.FromResult(new QueryResult(ChangeLogColumns, rows));
        }

        return Task.FromResult(QueryResult.Empty);
    }

    private void RecordInsert(string sql, IReadOnlyList<SqlParameterValue>? parameters)
    {
        var row = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        foreach (var col in ChangeLogColumns)
        {
            row[col] = null;
        }

        var m = Regex.Match(sql, @"\(([^)]+)\)\s+VALUES\s*\((.+)\)", RegexOptions.IgnoreCase | RegexOptions.Singleline, TimeSpan.FromSeconds(2));
        if (m.Success)
        {
            var cols = m.Groups[1].Value.Split(',').Select(c => c.Trim().Trim('"', '`', '[', ']').ToUpperInvariant()).ToList();
            var vals = SplitSqlValues(m.Groups[2].Value);
            for (var i = 0; i < Math.Min(cols.Count, vals.Count); i++)
            {
                if (!row.ContainsKey(cols[i]))
                {
                    continue;
                }

                var v = vals[i].Trim();
                if ((v.StartsWith('@') || v.StartsWith(':') || v.StartsWith('$')) && parameters is { Count: > 0 })
                {
                    var pName = v.TrimStart('@', ':', '$');
                    row[cols[i]] = GetParamString(parameters, pName);
                }
                else if (v == "?" && parameters is { Count: > 0 } && i < parameters.Count)
                {
                    row[cols[i]] = parameters[i].Value is null || parameters[i].Value == DBNull.Value
                        ? null
                        : Convert.ToString(parameters[i].Value, CultureInfo.InvariantCulture);
                }
                else
                {
                    row[cols[i]] = v.Equals("NULL", StringComparison.OrdinalIgnoreCase)
                        ? null
                        : v.Trim('\'').Replace("''", "'", StringComparison.Ordinal);
                }
            }
        }
        else if (parameters is { Count: > 0 })
        {
            foreach (var p in parameters)
            {
                var key = p.Name.TrimStart('@', ':', '$').ToUpperInvariant();
                if (row.ContainsKey(key))
                {
                    row[key] = p.Value is null || p.Value == DBNull.Value
                        ? null
                        : Convert.ToString(p.Value, CultureInfo.InvariantCulture);
                }
            }
        }

        if (row["ORDEREXECUTED"] is null)
        {
            var max = _changeLogRows
                .Select(r => int.TryParse(r.GetValueOrDefault("ORDEREXECUTED"), out var n) ? n : 0)
                .DefaultIfEmpty(0)
                .Max();
            row["ORDEREXECUTED"] = (max + 1).ToString(CultureInfo.InvariantCulture);
        }

        _changeLogRows.Add(row);
    }

    private void ApplyUpdate(string sql, IReadOnlyList<SqlParameterValue>? parameters)
    {
        var upper = sql.ToUpperInvariant();
        if (Regex.IsMatch(upper, @"[""`\[]?MD5SUM[""`\]]?\s*=\s*NULL\b", RegexOptions.None, TimeSpan.FromSeconds(1)))
        {
            foreach (var r in _changeLogRows)
            {
                r["MD5SUM"] = null;
            }

            return;
        }

        var (setClause, whereClause) = SplitSetAndWhere(sql);
        var id = GetParamString(parameters, "id") ?? ExtractQuotedCondition(whereClause, "ID");
        var author = GetParamString(parameters, "author") ?? ExtractQuotedCondition(whereClause, "AUTHOR");
        var filename = GetParamString(parameters, "filename") ?? ExtractQuotedCondition(whereClause, "FILENAME");
        var tag = GetParamString(parameters, "tag") ?? ExtractQuotedCondition(setClause, "TAG");
        var md5 = GetParamString(parameters, "md5sum") ?? ExtractQuotedCondition(setClause, "MD5SUM");

        foreach (var r in _changeLogRows)
        {
            var matches = (id is null || string.Equals(r.GetValueOrDefault("ID"), id, StringComparison.Ordinal)) &&
                          (author is null || string.Equals(r.GetValueOrDefault("AUTHOR"), author, StringComparison.Ordinal)) &&
                          (filename is null || string.Equals(r.GetValueOrDefault("FILENAME"), filename, StringComparison.Ordinal));
            if (!matches)
            {
                continue;
            }

            if (tag is not null)
            {
                r["TAG"] = tag;
            }

            if (md5 is not null)
            {
                r["MD5SUM"] = md5;
            }
        }
    }

    private void ApplyDelete(string sql, IReadOnlyList<SqlParameterValue>? parameters)
    {
        var whereIdx = FindTopLevelKeyword(sql, "WHERE");
        var whereClause = whereIdx >= 0 ? sql[(whereIdx + "WHERE".Length)..] : string.Empty;
        var id = GetParamString(parameters, "id") ?? ExtractQuotedCondition(whereClause, "ID");
        var author = GetParamString(parameters, "author") ?? ExtractQuotedCondition(whereClause, "AUTHOR");
        var filename = GetParamString(parameters, "filename") ?? ExtractQuotedCondition(whereClause, "FILENAME");

        if (id is null && author is null && filename is null)
        {
            _changeLogRows.Clear();
            return;
        }

        _changeLogRows.RemoveAll(r =>
            (id is null || string.Equals(r.GetValueOrDefault("ID"), id, StringComparison.Ordinal)) &&
            (author is null || string.Equals(r.GetValueOrDefault("AUTHOR"), author, StringComparison.Ordinal)) &&
            (filename is null || string.Equals(r.GetValueOrDefault("FILENAME"), filename, StringComparison.Ordinal)));
    }

    private void LoadCsv()
    {
        _changeLogRows.Clear();
        if (!File.Exists(ChangeLogCsvPath))
        {
            return;
        }

        var lines = File.ReadAllLines(ChangeLogCsvPath, Encoding.UTF8);
        if (lines.Length <= 1)
        {
            return;
        }

        var headers = ParseCsvLine(lines[0]);
        for (var i = 1; i < lines.Length; i++)
        {
            if (string.IsNullOrWhiteSpace(lines[i]))
            {
                continue;
            }

            var fields = ParseCsvLine(lines[i]);
            var row = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
            for (var c = 0; c < headers.Count; c++)
            {
                row[headers[c].ToUpperInvariant()] = c < fields.Count && fields[c].Length > 0 ? fields[c] : null;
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

        var sb = new StringBuilder();
        sb.AppendLine(SqlDialectHelpers.FormatCsvRow(ChangeLogColumns));
        foreach (var row in _changeLogRows)
        {
            var vals = new string[ChangeLogColumns.Length];
            for (var i = 0; i < ChangeLogColumns.Length; i++)
            {
                vals[i] = row.GetValueOrDefault(ChangeLogColumns[i]) ?? string.Empty;
            }

            sb.AppendLine(SqlDialectHelpers.FormatCsvRow(vals));
        }

        File.WriteAllText(ChangeLogCsvPath, sb.ToString(), Encoding.UTF8);
    }

    private static List<string> ParseCsvLine(string line)
    {
        var result = new List<string>();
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
        var result = new List<string>();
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

    private static string? GetParamString(IReadOnlyList<SqlParameterValue>? parameters, string name)
    {
        if (parameters is null)
        {
            return null;
        }

        foreach (var p in parameters)
        {
            var clean = p.Name.TrimStart('@', ':', '$');
            if (clean.Equals(name, StringComparison.OrdinalIgnoreCase))
            {
                return p.Value is null || p.Value == DBNull.Value
                    ? null
                    : Convert.ToString(p.Value, CultureInfo.InvariantCulture);
            }
        }

        return null;
    }

    private static (string SetClause, string WhereClause) SplitSetAndWhere(string sql)
    {
        var setIdx = FindTopLevelKeyword(sql, "SET");
        var whereIdx = FindTopLevelKeyword(sql, "WHERE");
        var setStart = setIdx >= 0 ? setIdx + "SET".Length : 0;
        var setEnd = whereIdx >= 0 ? whereIdx : sql.Length;
        var setClause = setStart <= setEnd ? sql[setStart..setEnd] : string.Empty;
        var whereClause = whereIdx >= 0 ? sql[(whereIdx + "WHERE".Length)..] : string.Empty;
        return (setClause, whereClause);
    }

    private static int FindTopLevelKeyword(string sql, string keyword)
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
                sql.AsSpan(i, keyword.Length).Equals(keyword.AsSpan(), StringComparison.OrdinalIgnoreCase))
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

    private static string? ExtractQuotedCondition(string sql, string columnName)
    {
        if (string.IsNullOrEmpty(sql))
        {
            return null;
        }

        var match = Regex.Match(
            sql,
            $@"(?:^|[^A-Za-z0-9_])[""`\[]?{Regex.Escape(columnName)}[""`\]]?\s*=\s*'((?:''|[^'])*)'",
            RegexOptions.IgnoreCase,
            TimeSpan.FromSeconds(1));
        return match.Success ? match.Groups[1].Value.Replace("''", "'", StringComparison.Ordinal) : null;
    }

    public void Dispose()
    {
        _isOpen = false;
    }

    public ValueTask DisposeAsync()
    {
        _isOpen = false;
        return ValueTask.CompletedTask;
    }

    private sealed class OfflineTransaction : IDatabaseTransaction
    {
        public Task CommitAsync(CancellationToken ct = default) => Task.CompletedTask;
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
