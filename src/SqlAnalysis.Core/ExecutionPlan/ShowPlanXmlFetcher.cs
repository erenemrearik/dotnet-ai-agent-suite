using System.Data;
using System.Globalization;
using System.Text;
using Microsoft.Data.SqlClient;

namespace SqlAnalysis.Core.ExecutionPlan;

/// <summary>Asks SQL Server for the estimated plan of a query without running it.</summary>
public interface IShowPlanXmlFetcher
{
    /// <summary>Returns the SHOWPLAN_XML document for <paramref name="sql"/>.</summary>
    /// <exception cref="ArgumentException">The query is not a single batch of SELECT and DECLARE statements.</exception>
    /// <exception cref="SqlException">The server could not compile the query.</exception>
    Task<string> FetchAsync(string sql, CancellationToken cancellationToken = default);
}

/// <summary>Limits for a plan request.</summary>
public sealed record ShowPlanFetchOptions
{
    public static ShowPlanFetchOptions Default { get; } = new();

    /// <summary>Seconds the server may spend compiling the query before the request is cancelled.</summary>
    public int CommandTimeoutSeconds { get; init; } = 10;

    /// <summary>Largest plan read from the server, in characters; reading stops as soon as it is passed.</summary>
    public int MaxPlanCharacters { get; init; } = 20_000_000;
}

/// <summary>
/// Fetches estimated plans with <c>SET SHOWPLAN_XML ON</c>, under which SQL Server compiles
/// statements but does not execute them. Queries are validated first (see
/// <see cref="ShowPlanQueryValidator"/>). Use a login that has only <c>db_datareader</c> and
/// <c>SHOWPLAN</c>: the connection itself cannot be made read-only from the client side.
/// </summary>
public sealed class ShowPlanXmlFetcher : IShowPlanXmlFetcher
{
    private readonly string _connectionString;
    private readonly ShowPlanFetchOptions _options;

    public ShowPlanXmlFetcher(string connectionString, ShowPlanFetchOptions? options = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
        _options = options ?? ShowPlanFetchOptions.Default;
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(_options.CommandTimeoutSeconds);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(_options.MaxPlanCharacters);

        // ReadOnly intent only routes to readable secondaries; it is set so the request lands there
        // when one exists, not as a safety guarantee.
        _connectionString = new SqlConnectionStringBuilder(connectionString)
        {
            ApplicationIntent = ApplicationIntent.ReadOnly,
        }.ConnectionString;
    }

    public async Task<string> FetchAsync(string sql, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(sql);
        if (ShowPlanQueryValidator.FindProblem(sql) is { } problem)
        {
            throw new ArgumentException(problem, nameof(sql));
        }

        var connection = new SqlConnection(_connectionString);
        await using (connection.ConfigureAwait(false))
        {
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);

            // SET SHOWPLAN_XML must be the only statement in its batch, and it applies to the
            // session, so the query has to run on this same open connection.
            await ExecuteAsync(connection, "SET SHOWPLAN_XML ON;", cancellationToken).ConfigureAwait(false);
            try
            {
                return await ReadPlanAsync(connection, sql, cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                await SwitchOffAsync(connection).ConfigureAwait(false);
            }
        }
    }

    private async Task<string> ReadPlanAsync(SqlConnection connection, string sql, CancellationToken cancellationToken)
    {
        var command = new SqlCommand(sql, connection) { CommandTimeout = _options.CommandTimeoutSeconds };
        await using (command.ConfigureAwait(false))
        {
            // SequentialAccess streams the column, so an oversized plan is never held in memory whole.
            var reader = await command.ExecuteReaderAsync(
                    CommandBehavior.SingleResult | CommandBehavior.SequentialAccess, cancellationToken)
                .ConfigureAwait(false);
            await using (reader.ConfigureAwait(false))
            {
                // One batch yields one row holding one ShowPlanXML document for all its statements.
                if (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                {
                    var plan = await ReadBoundedAsync(reader, cancellationToken).ConfigureAwait(false);
                    if (plan is not null)
                    {
                        return plan;
                    }

                    command.Cancel(); // Stop the server streaming the rest before the reader drains it.
                    throw new InvalidOperationException(
                        $"The plan is larger than {_options.MaxPlanCharacters.ToString("N0", CultureInfo.InvariantCulture)} characters.");
                }
            }
        }

        throw new InvalidOperationException("SQL Server returned no plan for the query.");
    }

    /// <summary>Reads the plan column, or returns null once it passes the size limit.</summary>
    private async Task<string?> ReadBoundedAsync(SqlDataReader reader, CancellationToken cancellationToken)
    {
        using var text = reader.GetTextReader(0);
        var plan = new StringBuilder();
        var buffer = new char[8192];
        int read;
        while ((read = await text.ReadAsync(buffer.AsMemory(), cancellationToken).ConfigureAwait(false)) > 0)
        {
            if (plan.Length + read > _options.MaxPlanCharacters)
            {
                return null;
            }

            plan.Append(buffer, 0, read);
        }

        return plan.ToString();
    }

    private async Task ExecuteAsync(SqlConnection connection, string sql, CancellationToken cancellationToken)
    {
        var command = new SqlCommand(sql, connection) { CommandTimeout = _options.CommandTimeoutSeconds };
        await using (command.ConfigureAwait(false))
        {
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Turns SHOWPLAN off before the connection returns to the pool. If that fails the pool is
    /// cleared, so a later caller can never get a session that silently skips execution.
    /// </summary>
    private async Task SwitchOffAsync(SqlConnection connection)
    {
        try
        {
            await ExecuteAsync(connection, "SET SHOWPLAN_XML OFF;", CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception e) when (e is SqlException or InvalidOperationException)
        {
            SqlConnection.ClearPool(connection);
        }
    }
}
