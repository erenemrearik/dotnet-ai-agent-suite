namespace SqlAnalysis.Core.Models;

/// <summary>The kinds of repetition the log analyzer reports.</summary>
public enum LogFindingKind
{
    /// <summary>One query shape ran many times with different or hidden parameter values.</summary>
    NPlusOne,

    /// <summary>The same query with the same values ran many times.</summary>
    DuplicateQuery,

    /// <summary>The same write ran many times, usually SaveChanges inside a loop.</summary>
    RepeatedWrite,

    /// <summary>The same stored procedure was called many times; whether it reads or writes is not known.</summary>
    RepeatedProcedure,
}

/// <summary>One statement that ran repeatedly. Parameter values and SQL literals are left out.</summary>
/// <param name="Kind">What kind of repetition it is.</param>
/// <param name="Severity">How much it is likely to cost.</param>
/// <param name="Executions">Runs in the worst request, or in the whole log when requests are not known.</param>
/// <param name="TotalMilliseconds">Sum of the logged durations of those runs.</param>
/// <param name="RequestsAffected">Requests that repeat it; 0 when requests are not known.</param>
/// <param name="Endpoint">Route or action of the worst request, when it was logged.</param>
/// <param name="LineNumber">1-based log line of the first of those runs.</param>
/// <param name="Sql">The statement with literals, and words that may not be SQL, replaced by <c>?</c>; cut when long.</param>
/// <param name="Tag">Comment in front of the statement, such as one from <c>TagWith</c>.</param>
/// <param name="PrecedingSql">The statement just before the first run: often the query being looped over.</param>
/// <param name="Message">What it means and what to do.</param>
public sealed record LogFinding(
    LogFindingKind Kind,
    Severity Severity,
    int Executions,
    long TotalMilliseconds,
    int RequestsAffected,
    string? Endpoint,
    int LineNumber,
    string Sql,
    string? Tag,
    string? PrecedingSql,
    string Message);

/// <summary>Repeated statements found in an EF Core command log.</summary>
/// <param name="CommandCount">Executed commands read from the log.</param>
/// <param name="RequestCount">Requests that ran at least one command; 0 when the log does not show requests.</param>
/// <param name="Findings">Findings, most severe first, capped at the configured maximum.</param>
/// <param name="Truncated">True when findings were dropped to respect the cap.</param>
/// <param name="Note">What limits the result, such as a log without commands; null when nothing does.</param>
public sealed record LogAnalysis(
    int CommandCount,
    int RequestCount,
    IReadOnlyList<LogFinding> Findings,
    bool Truncated,
    string? Note);
