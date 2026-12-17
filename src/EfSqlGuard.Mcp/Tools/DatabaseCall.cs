using Microsoft.Data.SqlClient;
using ModelContextProtocol;

namespace EfSqlGuard.Mcp.Tools;

/// <summary>
/// Runs a database-backed tool call and turns the expected failures into tool errors the agent
/// can act on, without exposing the configured connection.
/// </summary>
internal static class DatabaseCall
{
    public static async Task<T> RunAsync<T>(Func<Task<T>> call, string? connectionString, string failure)
    {
        try
        {
            return await call().ConfigureAwait(false);
        }
        catch (ArgumentException e)
        {
            throw new McpException(e.Message, e); // The input was refused before reaching the server.
        }
        catch (SqlException e)
        {
            throw new McpException(SqlServerErrors.Describe(e, connectionString, failure), e);
        }
        catch (InvalidOperationException e)
        {
            throw new McpException(SqlServerErrors.Redact(e.Message, connectionString), e);
        }
    }
}
