namespace SqlAnalysis.Core.Models;

/// <summary>
/// Indexes, approximate row counts and foreign keys of the requested tables. <c>Tables</c> holds
/// the tables found, in request order; <c>NotFound</c> the requested names that match no table
/// the login can see; <c>Truncated</c> is true when an index, foreign key or column list was cut short.
/// </summary>
public sealed record SchemaSummary(
    IReadOnlyList<TableSummary> Tables,
    IReadOnlyList<string> NotFound,
    bool Truncated);

/// <summary>
/// One table. <c>Name</c> is a quoted two-part name such as <c>[dbo].[Orders]</c>.
/// <c>ApproximateRowCount</c> comes from <c>sys.partitions</c> and can lag behind the table.
/// <c>IsHeap</c> is true when a disk-based table has no clustered index; memory-optimized
/// tables are never reported as heaps.
/// </summary>
public sealed record TableSummary(
    string Name,
    long ApproximateRowCount,
    bool IsHeap,
    IReadOnlyList<IndexSummary> Indexes,
    IReadOnlyList<ForeignKeySummary> ForeignKeys);

/// <summary>
/// One index. <c>Type</c> is SQL Server's type, e.g. <c>CLUSTERED</c>, <c>NONCLUSTERED</c> or
/// <c>CLUSTERED COLUMNSTORE</c>. <c>KeyColumns</c> are in key order, descending ones ending in
/// <c> DESC</c>; columnstore indexes have none and list their columns in <c>IncludedColumns</c>.
/// <c>Filter</c> is null for unfiltered indexes, and also when the login lacks VIEW DEFINITION,
/// which <c>IsFiltered</c> still shows.
/// </summary>
public sealed record IndexSummary(
    string Name,
    string Type,
    bool IsUnique,
    bool IsPrimaryKey,
    bool IsDisabled,
    IReadOnlyList<string> KeyColumns,
    IReadOnlyList<string> IncludedColumns,
    bool IsFiltered,
    string? Filter);

/// <summary>
/// One foreign key of the table. <c>OnDelete</c> is SQL Server's action, e.g. <c>NO_ACTION</c> or
/// <c>CASCADE</c>. <c>HasSupportingIndex</c> is true when an enabled index on this table starts
/// with exactly the key's columns, so changes to the referenced row can seek instead of scanning
/// this table. <c>IsTrusted</c> is false when the constraint is disabled or was enabled without
/// checking existing rows.
/// </summary>
public sealed record ForeignKeySummary(
    string Name,
    IReadOnlyList<string> Columns,
    string ReferencedTable,
    IReadOnlyList<string> ReferencedColumns,
    string OnDelete,
    bool HasSupportingIndex,
    bool IsTrusted);
