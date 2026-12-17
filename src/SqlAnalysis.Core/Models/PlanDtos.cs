namespace SqlAnalysis.Core.Models;

/// <summary>The kinds of plan problem the summarizer reports.</summary>
public enum PlanFindingKind
{
    /// <summary>A heap is scanned and filtered row by row.</summary>
    TableScan,

    /// <summary>A clustered or nonclustered index is scanned and filtered row by row.</summary>
    IndexScan,

    /// <summary>Columns are fetched from the clustered index once per row found by another index.</summary>
    KeyLookup,

    /// <summary>Columns are fetched from a heap once per row found by another index.</summary>
    RidLookup,

    /// <summary>A data type conversion stops the optimizer from seeking or estimating well.</summary>
    ImplicitConversion,

    /// <summary>A join has no predicate, so every row is matched with every row.</summary>
    NoJoinPredicate,

    /// <summary>The optimizer had no statistics for some columns and guessed their selectivity.</summary>
    ColumnsWithNoStatistics,
}

/// <summary>One problem found in an estimated execution plan.</summary>
/// <param name="Kind">What kind of problem it is.</param>
/// <param name="Severity">How much it is likely to cost on a real workload.</param>
/// <param name="StatementId">1-based statement in the batch, as SQL Server numbers it.</param>
/// <param name="Message">Short description naming the table, index or expression involved.</param>
public sealed record PlanFinding(
    PlanFindingKind Kind,
    Severity Severity,
    int StatementId,
    string Message);

/// <summary>An index SQL Server's optimizer reported as missing for the plan.</summary>
/// <param name="Table">Table as <c>[schema].[table]</c>.</param>
/// <param name="ImpactPercent">The optimizer's estimate of the cost it would save, 0-100.</param>
/// <param name="KeyColumns">Equality columns first, then inequality columns, as SQL Server suggests.</param>
/// <param name="IncludedColumns">Columns the index should carry to avoid lookups.</param>
/// <param name="StatementId">1-based statement in the batch the suggestion belongs to.</param>
public sealed record MissingIndexSuggestion(
    string Table,
    double ImpactPercent,
    IReadOnlyList<string> KeyColumns,
    IReadOnlyList<string> IncludedColumns,
    int StatementId);

/// <summary>Token-lean summary of a SHOWPLAN_XML document.</summary>
/// <param name="Severity">The most severe finding, or <see cref="Severity.Low"/> when there are none.</param>
/// <param name="EstimatedSubtreeCost">Sum of the optimizer's cost estimates for every statement.</param>
/// <param name="Findings">Findings, most severe first, capped at the configured maximum.</param>
/// <param name="MissingIndexes">Missing-index suggestions, highest impact first, capped at the configured maximum.</param>
/// <param name="Truncated">True when findings or suggestions were dropped to respect the caps.</param>
public sealed record PlanSummary(
    Severity Severity,
    double EstimatedSubtreeCost,
    IReadOnlyList<PlanFinding> Findings,
    IReadOnlyList<MissingIndexSuggestion> MissingIndexes,
    bool Truncated);
