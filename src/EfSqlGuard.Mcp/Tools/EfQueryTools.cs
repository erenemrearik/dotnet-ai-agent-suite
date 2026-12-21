using System.ComponentModel;
using ModelContextProtocol.Server;
using SqlAnalysis.Core.ExecutionPlan;
using SqlAnalysis.Core.Models;

namespace EfSqlGuard.Mcp.Tools;

[McpServerToolType]
public sealed class EfQueryTools(
    IShowPlanXmlFetcher fetcher,
    IShowPlanSummarizer summarizer,
    EfSqlGuardOptions options)
{
    [McpServerTool(
        Name = "analyze_ef_query",
        Title = "Analyze EF Core query plan",
        ReadOnly = true,
        Idempotent = true,
        OpenWorld = false)]
    [Description("Diagnose slow SELECTs with an estimated plan (requires SQL Server SHOWPLAN) "
        + "without running the query. JSON includes "
        + "severity, estimatedSubtreeCost, findings (scans, lookups, implicit conversions), "
        + "missingIndexes and truncated. Verify current indexes with inspect_schema_safe.")]
    public async Task<PlanSummary> AnalyzeEfQueryAsync(
        [Description("One SELECT batch with optional DECLAREs from EF Core ToQueryString() "
            + "(default max 2,000,000 characters).")] string sql,
        CancellationToken cancellationToken)
    {
        ToolInput.Require(sql, nameof(sql), options.MaxSqlCharacters);

        var plan = await DatabaseCall.RunAsync(
            () => fetcher.FetchAsync(sql, cancellationToken),
            options.ConnectionString,
            "SQL Server could not compile the query").ConfigureAwait(false);

        return summarizer.Summarize(plan);
    }
}
