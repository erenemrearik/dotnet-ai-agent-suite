using ModelContextProtocol;
using SqlAnalysis.Core.ExecutionPlan;
using SqlAnalysis.Core.Models;
using SqlAnalysis.Core.Schema;

namespace EfSqlGuard.Mcp;

/// <summary>
/// A database-backed service built from the configured connection string. When none is set, or it
/// does not parse, using the service raises a tool error that tells the agent how to configure one.
/// </summary>
internal sealed class Configured<T>
    where T : class
{
    internal const string NotConfiguredMessage =
        $"No database is configured. Set {EfSqlGuardOptions.ConnectionVariable} in the MCP server's environment "
        + "to a connection string for a login with only db_datareader and SHOWPLAN.";

    // The parser's message can quote parts of the connection string, so it is not passed on.
    internal const string InvalidMessage =
        $"{EfSqlGuardOptions.ConnectionVariable} is not a valid SQL Server connection string.";

    private readonly T? _service;
    private readonly string _unavailableMessage = NotConfiguredMessage;

    public Configured(EfSqlGuardOptions options, Func<string, T> create)
    {
        if (options.ConnectionString is not { } connectionString)
        {
            return;
        }

        try
        {
            _service = create(connectionString);
        }
        catch (ArgumentException)
        {
            _unavailableMessage = InvalidMessage;
        }
    }

    public T Service => _service ?? throw new McpException(_unavailableMessage);
}

internal sealed class ConfiguredShowPlanFetcher(EfSqlGuardOptions options) : IShowPlanXmlFetcher
{
    private readonly Configured<ShowPlanXmlFetcher> _fetcher = new(options, c => new ShowPlanXmlFetcher(c));

    public Task<string> FetchAsync(string sql, CancellationToken cancellationToken = default) =>
        _fetcher.Service.FetchAsync(sql, cancellationToken);
}

internal sealed class ConfiguredMigrationDatabaseReader(EfSqlGuardOptions options) : IMigrationDatabaseReader
{
    private readonly Configured<MigrationDatabaseReader> _reader = new(options, c => new MigrationDatabaseReader(c));

    public Task<MigrationDatabase> ReadAsync(IReadOnlyCollection<string> tableNames, CancellationToken cancellationToken = default) =>
        _reader.Service.ReadAsync(tableNames, cancellationToken);
}

internal sealed class ConfiguredSchemaInspector(EfSqlGuardOptions options) : ISchemaInspector
{
    private readonly Configured<SchemaInspector> _inspector = new(options, c => new SchemaInspector(c));

    public Task<SchemaSummary> InspectAsync(IReadOnlyList<string> tableNames, CancellationToken cancellationToken = default) =>
        _inspector.Service.InspectAsync(tableNames, cancellationToken);
}
