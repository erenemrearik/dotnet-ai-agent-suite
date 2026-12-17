using System.ComponentModel;
using Microsoft.Data.SqlClient;
using ModelContextProtocol;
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
        OpenWorld = false,
        UseStructuredContent = true)]
    [Description("Gets SQL Server's estimated plan for a query without running it and reports scans, "
        + "lookups, implicit conversions and missing indexes. Send SELECT with DECLARE lines for "
        + "parameters, as EF Core's ToQueryString() writes it.")]
    public async Task<PlanSummary> AnalyzeEfQueryAsync(
        [Description("One batch of SELECT and DECLARE statements.")] string sql,
        CancellationToken cancellationToken)
    {
        ToolInput.Require(sql, nameof(sql), options.MaxSqlCharacters);

        string plan;
        try
        {
            plan = await fetcher.FetchAsync(sql, cancellationToken).ConfigureAwait(false);
        }
        catch (ArgumentException e)
        {
            throw new McpException(e.Message, e); // The query was refused before reaching the server.
        }
        catch (SqlException e)
        {
            throw new McpException(SqlServerErrors.Describe(e, options.ConnectionString), e);
        }
        catch (InvalidOperationException e)
        {
            throw new McpException(SqlServerErrors.Redact(e.Message, options.ConnectionString), e);
        }

        return summarizer.Summarize(plan);
    }
}
