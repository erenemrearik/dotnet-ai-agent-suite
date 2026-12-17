namespace EfSqlGuard.Mcp;

/// <summary>Server settings, read from environment variables set in the MCP client's config.</summary>
public sealed record EfSqlGuardOptions
{
    /// <summary>Environment variable that holds the SQL Server connection string.</summary>
    public const string ConnectionVariable = "EF_SQL_GUARD_CONNECTION";

    /// <summary>
    /// Connection string used for estimated plans, or null when the server runs without a database
    /// (migration audits still work). Never logged or returned to the client.
    /// </summary>
    public string? ConnectionString { get; init; }

    /// <summary>Largest SQL text a tool accepts, in characters.</summary>
    public int MaxSqlCharacters { get; init; } = 2_000_000;

    public static EfSqlGuardOptions FromEnvironment() => new()
    {
        ConnectionString = Environment.GetEnvironmentVariable(ConnectionVariable) is { Length: > 0 } value
            ? value
            : null,
    };
}
