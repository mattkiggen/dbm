using Dbm.Core.Changes;

namespace Dbm.Core.Sql;

public sealed record SqlParameterValue(
    string Name,
    object? Value,
    LoadDataColumnType? ColumnType = null);

public sealed record SqlStatement(
    string Sql,
    IReadOnlyList<SqlParameterValue>? Parameters = null);
