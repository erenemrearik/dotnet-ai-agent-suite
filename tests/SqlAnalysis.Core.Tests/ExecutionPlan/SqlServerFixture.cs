using Microsoft.Data.SqlClient;

namespace SqlAnalysis.Core.Tests.ExecutionPlan;

/// <summary>
/// Creates a throw-away database for plan tests. Uses the server in the
/// <c>SQLANALYSIS_TEST_SQLSERVER</c> connection string, or LocalDB on Windows; when neither is
/// reachable the tests that need it are skipped.
/// </summary>
public sealed class SqlServerFixture : IAsyncLifetime
{
    public const int EventLogRows = 5_000;

    private const string EnvironmentVariable = "SQLANALYSIS_TEST_SQLSERVER";
    private readonly string _databaseName = $"SqlAnalysisTests_{Guid.NewGuid():N}";
    private string? _serverConnectionString;

    /// <summary>Connection string for the test database, or null when no server is available.</summary>
    public string? ConnectionString { get; private set; }

    public string SkipReason { get; private set; } = string.Empty;

    public async ValueTask InitializeAsync()
    {
        var server = Environment.GetEnvironmentVariable(EnvironmentVariable);
        if (string.IsNullOrWhiteSpace(server))
        {
            if (!OperatingSystem.IsWindows())
            {
                SkipReason = $"No SQL Server: set {EnvironmentVariable} to run plan integration tests.";
                return;
            }

            server = @"Server=(localdb)\MSSQLLocalDB;Integrated Security=true;TrustServerCertificate=true;Connect Timeout=60";
        }

        var master = new SqlConnectionStringBuilder(server) { InitialCatalog = "master" }.ConnectionString;
        try
        {
            // Only an unreachable server skips the tests; any later setup error fails them.
            await using var probe = new SqlConnection(master);
            await probe.OpenAsync();
        }
        catch (SqlException e)
        {
            SkipReason = $"SQL Server is not reachable: {e.Message}";
            return;
        }

        await ExecuteAsync(master, $"CREATE DATABASE [{_databaseName}];");
        _serverConnectionString = master; // From here on DisposeAsync drops the database.

        // Max Pool Size = 1 makes every test reuse the same physical session, so a SHOWPLAN
        // setting left on by the fetcher would show up in the next query.
        ConnectionString = new SqlConnectionStringBuilder(server)
        {
            InitialCatalog = _databaseName,
            MaxPoolSize = 1,
        }.ConnectionString;

        try
        {
            await ExecuteAsync(ConnectionString, $"""
                CREATE TABLE dbo.EventLog (Id int NOT NULL, Kind varchar(20) NOT NULL);
                CREATE TABLE dbo.Orders (Id int NOT NULL PRIMARY KEY, CustomerId int NOT NULL, Total decimal(10,2) NOT NULL);
                CREATE INDEX IX_Orders_CustomerId ON dbo.Orders (CustomerId);
                WITH n AS (SELECT TOP ({EventLogRows}) ROW_NUMBER() OVER (ORDER BY (SELECT NULL)) AS i
                           FROM sys.all_objects a CROSS JOIN sys.all_objects b)
                INSERT dbo.EventLog (Id, Kind) SELECT i, CONCAT('k', i % 50) FROM n;
                INSERT dbo.Orders (Id, CustomerId, Total) SELECT Id, Id % 500, 1 FROM dbo.EventLog;
                """);

            // Schema tests use their own schema, so plan tests keep seeing the same dbo tables.
            await ExecuteAsync(ConnectionString, "CREATE SCHEMA shop;");
            await ExecuteAsync(ConnectionString, """
                CREATE TABLE shop.Customers (Id int NOT NULL CONSTRAINT PK_Customers PRIMARY KEY,
                    Email nvarchar(200) NOT NULL, Deleted bit NOT NULL);
                CREATE UNIQUE INDEX UX_Customers_Email ON shop.Customers (Email) WHERE Deleted = 0;
                CREATE TABLE shop.Products (Id int NOT NULL CONSTRAINT PK_Products PRIMARY KEY);
                CREATE TABLE shop.[Order Lines] (OrderId int NOT NULL, LineNumber int NOT NULL, CustomerId int NOT NULL,
                    ProductId int NOT NULL, Qty int NOT NULL,
                    CONSTRAINT PK_OrderLines PRIMARY KEY (OrderId, LineNumber),
                    CONSTRAINT FK_OrderLines_Customers FOREIGN KEY (CustomerId) REFERENCES shop.Customers (Id) ON DELETE CASCADE,
                    CONSTRAINT FK_OrderLines_Products FOREIGN KEY (ProductId) REFERENCES shop.Products (Id));
                CREATE INDEX IX_OrderLines_CustomerId ON shop.[Order Lines] (CustomerId);
                CREATE INDEX IX_OrderLines_Qty ON shop.[Order Lines] (Qty DESC) INCLUDE (ProductId);
                CREATE INDEX IX_OrderLines_ProductId_Positive ON shop.[Order Lines] (ProductId) WHERE Qty > 0;
                CREATE TABLE shop.Orders (Id int NOT NULL);
                CREATE TABLE shop.Documents (Id int NOT NULL CONSTRAINT PK_Documents PRIMARY KEY, Body xml NULL,
                    Location geography NULL);
                CREATE PRIMARY XML INDEX PXML_Documents_Body ON shop.Documents (Body);
                CREATE SPATIAL INDEX SIX_Documents_Location ON shop.Documents (Location);
                INSERT shop.Customers VALUES (1, N'a', 0), (2, N'b', 0), (3, N'c', 1);
                """);
        }
        catch
        {
            // xUnit may not dispose a fixture whose setup failed; drop the database here, then fail.
            await DropDatabaseAsync();
            throw;
        }
    }

    public async ValueTask DisposeAsync() => await DropDatabaseAsync();

    private async Task DropDatabaseAsync()
    {
        if (_serverConnectionString is null)
        {
            return;
        }

        SqlConnection.ClearAllPools();
        await ExecuteAsync(_serverConnectionString, $"""
            ALTER DATABASE [{_databaseName}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE;
            DROP DATABASE [{_databaseName}];
            """);
        _serverConnectionString = null;
    }

    /// <summary>
    /// Counts rows over the same connection string the fetcher builds (it adds ReadOnly intent),
    /// so the query lands in the fetcher's one-connection pool and reuses its session.
    /// </summary>
    public async Task<int> CountEventLogRowsAsync()
    {
        var sameAsFetcher = new SqlConnectionStringBuilder(ConnectionString)
        {
            ApplicationIntent = ApplicationIntent.ReadOnly,
        }.ConnectionString;
        await using var connection = new SqlConnection(sameAsFetcher);
        await connection.OpenAsync();
        await using var command = new SqlCommand("SELECT COUNT(*) FROM dbo.EventLog;", connection);
        return (int)(await command.ExecuteScalarAsync())!;
    }

    private static async Task ExecuteAsync(string connectionString, string sql)
    {
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new SqlCommand(sql, connection) { CommandTimeout = 120 };
        await command.ExecuteNonQueryAsync();
    }
}
