using ModelContextProtocol;
using SqlAnalysis.Core.ExecutionPlan;

namespace EfSqlGuard.Mcp;

/// <summary>
/// The plan fetcher the tools use: the real fetcher when a valid connection string is configured,
/// otherwise a clear error telling the agent how to configure one.
/// </summary>
internal sealed class ConfiguredShowPlanFetcher : IShowPlanXmlFetcher
{
    internal const string NotConfiguredMessage =
        $"No database is configured. Set {EfSqlGuardOptions.ConnectionVariable} in the MCP server's environment "
        + "to a connection string for a login with only db_datareader and SHOWPLAN.";

    // The parser's message can quote parts of the connection string, so it is not passed on.
    internal const string InvalidMessage =
        $"{EfSqlGuardOptions.ConnectionVariable} is not a valid SQL Server connection string.";

    private readonly ShowPlanXmlFetcher? _fetcher;
    private readonly string _unavailableMessage = NotConfiguredMessage;

    public ConfiguredShowPlanFetcher(EfSqlGuardOptions options)
    {
        if (options.ConnectionString is not { } connectionString)
        {
            return;
        }

        try
        {
            _fetcher = new ShowPlanXmlFetcher(connectionString);
        }
        catch (ArgumentException)
        {
            _unavailableMessage = InvalidMessage;
        }
    }

    public Task<string> FetchAsync(string sql, CancellationToken cancellationToken = default) =>
        _fetcher?.FetchAsync(sql, cancellationToken) ?? throw new McpException(_unavailableMessage);
}
