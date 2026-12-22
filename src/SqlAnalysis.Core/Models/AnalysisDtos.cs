using System.Text.Json.Serialization;

namespace SqlAnalysis.Core.Models;

/// <summary>How much a finding matters. Ordered from least to most severe.</summary>
public enum Severity
{
    Low,
    Medium,
    High,
    Critical,
}

/// <summary>One problem found in a migration script.</summary>
/// <param name="RuleId">Stable rule identifier, e.g. <c>ESG001</c>.</param>
/// <param name="Severity">How dangerous the statement is for a live database.</param>
/// <param name="LineNumber">1-based line in the analysed script.</param>
/// <param name="Message">What is wrong, naming the table/column involved.</param>
/// <param name="SafeAlternative">How to get the same result without the risk.</param>
public sealed record MigrationFinding(
    string RuleId,
    Severity Severity,
    int LineNumber,
    string Message,
    string SafeAlternative);

/// <summary>Token-lean result of a migration audit.</summary>
/// <param name="IsSafeForZeroDowntime">False when any finding is <see cref="Severity.Medium"/> or worse.</param>
/// <param name="Findings">Findings ordered by line, capped at the configured maximum.</param>
/// <param name="Truncated">True when findings were dropped to respect the cap.</param>
/// <param name="DatabaseNote">
/// How a configured database was used in the audit, or why it was not; null when none was needed.
/// </param>
public sealed record MigrationAuditResult(
    bool IsSafeForZeroDowntime,
    IReadOnlyList<MigrationFinding> Findings,
    bool Truncated,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? DatabaseNote = null);
