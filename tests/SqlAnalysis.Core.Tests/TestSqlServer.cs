using Microsoft.Data.SqlClient;

namespace SqlAnalysis.Core.Tests;

/// <summary>
/// Finds the SQL Server that integration tests use: the server in the
/// <c>SQLANALYSIS_TEST_SQLSERVER</c> connection string, or LocalDB on Windows. LocalDB is
/// optional and the tests skip without it; a server named in the variable must answer, so a run
/// that is meant to cover SQL Server cannot pass by skipping every test that needs it.
/// </summary>
public static class TestSqlServer
{
    public const string EnvironmentVariable = "SQLANALYSIS_TEST_SQLSERVER";

    private const string LocalDb =
        @"Server=(localdb)\MSSQLLocalDB;Integrated Security=true;TrustServerCertificate=true;Connect Timeout=60";

    private static readonly Lazy<Task<(string? Master, string SkipReason)>> Server = new(FindAsync);

    /// <summary>Connection string for the server's master database, or null and the reason to skip.</summary>
    public static Task<(string? Master, string SkipReason)> GetAsync() => Server.Value;

    public static bool IsLocalDb(string connectionString) =>
        new SqlConnectionStringBuilder(connectionString).DataSource
            .StartsWith("(localdb)", StringComparison.OrdinalIgnoreCase);

    public static async Task ExecuteAsync(string connectionString, string sql)
    {
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new SqlCommand(sql, connection) { CommandTimeout = 120 };
        await command.ExecuteNonQueryAsync();
    }

    public static async Task<T> ScalarAsync<T>(string connectionString, string sql)
    {
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new SqlCommand(sql, connection);
        return (T)(await command.ExecuteScalarAsync())!;
    }

    private static async Task<(string? Master, string SkipReason)> FindAsync()
    {
        var configured = Environment.GetEnvironmentVariable(EnvironmentVariable);
        string server;
        if (!string.IsNullOrWhiteSpace(configured))
        {
            server = configured;
        }
        else if (OperatingSystem.IsWindows())
        {
            server = LocalDb;
        }
        else
        {
            return (null, $"No SQL Server: set {EnvironmentVariable} to run the SQL Server tests.");
        }

        var master = new SqlConnectionStringBuilder(server) { InitialCatalog = "master" }.ConnectionString;
        try
        {
            await using var probe = new SqlConnection(master);
            await probe.OpenAsync();
        }
        catch (SqlException e) when (string.IsNullOrWhiteSpace(configured))
        {
            return (null, $"SQL Server LocalDB is not reachable: {e.Message}");
        }

        return (master, string.Empty);
    }
}

/// <summary>A throw-away database, dropped on dispose.</summary>
public sealed class TestDatabase : IAsyncDisposable
{
    private readonly string _master;
    private bool _dropped;

    private TestDatabase(string master, string name)
    {
        _master = master;
        Name = name;
        ConnectionString = new SqlConnectionStringBuilder(master) { InitialCatalog = name }.ConnectionString;
    }

    public string Name { get; }

    public string ConnectionString { get; }

    public static async Task<TestDatabase> CreateAsync(string master, string prefix)
    {
        var name = $"{prefix}_{Guid.NewGuid():N}";
        await TestSqlServer.ExecuteAsync(master, $"CREATE DATABASE [{name}];");
        return new TestDatabase(master, name);
    }

    public async ValueTask DisposeAsync()
    {
        if (_dropped)
        {
            return;
        }

        _dropped = true;
        SqlConnection.ClearAllPools();
        await TestSqlServer.ExecuteAsync(_master, $"""
            ALTER DATABASE [{Name}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE;
            DROP DATABASE [{Name}];
            """);
    }
}
