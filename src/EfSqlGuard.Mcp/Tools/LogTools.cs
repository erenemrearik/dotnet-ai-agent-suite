using System.ComponentModel;
using ModelContextProtocol;
using ModelContextProtocol.Server;
using SqlAnalysis.Core.CommandLog;
using SqlAnalysis.Core.Models;

namespace EfSqlGuard.Mcp.Tools;

[McpServerToolType]
public sealed class LogTools(IEfLogAnalyzer analyzer, EfSqlGuardOptions options)
{
    [McpServerTool(
        Name = "analyze_ef_log",
        Title = "Find N+1 queries in an EF Core log",
        ReadOnly = true,
        Idempotent = true,
        OpenWorld = false)]
    [Description("Find N+1, duplicate queries and row-by-row writes in EF Core 'Executed DbCommand' "
        + "logs, per request. JSON: findings (kind, executions, endpoint, sql "
        + "without values, precedingSql, message), note.")]
    public LogAnalysis AnalyzeEfLog(
        [Description("Absolute path of a local log file (preferred).")] string? logPath = null,
        [Description("Log text, if there is no file.")] string? logText = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(logPath) == string.IsNullOrWhiteSpace(logText))
        {
            throw new McpException("Pass either logPath or logText.");
        }

        using TextReader reader = string.IsNullOrWhiteSpace(logPath) ? new StringReader(logText!) : LogFile.Open(logPath);
        try
        {
            return analyzer.Analyze(LogFile.Lines(reader, options.MaxLogCharacters, cancellationToken));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new McpException("The log file could not be read to the end.", e);
        }
    }
}
