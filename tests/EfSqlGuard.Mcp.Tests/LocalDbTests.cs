using Microsoft.Data.SqlClient;
using ModelContextProtocol.Protocol;

namespace EfSqlGuard.Mcp.Tests;

/// <summary>End-to-end calls against SQL Server LocalDB; skipped where it is not available.</summary>
public sealed class LocalDbTests
{
    private const string LocalDb =
        @"Server=(localdb)\MSSQLLocalDB;Database=master;Integrated Security=true;Connect Timeout=30";

    private static async Task SkipUnlessLocalDbAsync()
    {
        var available = false;
        if (OperatingSystem.IsWindows())
        {
            try
            {
                await using var connection = new SqlConnection(LocalDb);
                await connection.OpenAsync(TestContext.Current.CancellationToken);
                available = true;
            }
            catch (SqlException)
            {
            }
        }

        Assert.SkipUnless(available, "SQL Server LocalDB is not available.");
    }

    [Fact]
    public async Task Returns_a_real_plan_summary()
    {
        await SkipUnlessLocalDbAsync();
        await using var server = await InMemoryServer.StartAsync(new EfSqlGuardOptions { ConnectionString = LocalDb });

        var result = await server.CallAsync(
            "analyze_ef_query", "sql", "DECLARE @type nvarchar(2) = N'U';\nSELECT name FROM sys.objects WHERE type = @type;");

        result.IsError.ShouldNotBe(true);
        result.Content.OfType<TextContentBlock>().ShouldHaveSingleItem().Text.ShouldContain("\"findings\"");
    }

    [Fact]
    public async Task Compile_errors_are_bounded()
    {
        await SkipUnlessLocalDbAsync();
        await using var server = await InMemoryServer.StartAsync(new EfSqlGuardOptions { ConnectionString = LocalDb });
        var columns = string.Join(", ", Enumerable.Range(1, 40).Select(i => $"missing_column_{i}"));

        var result = await server.CallAsync("analyze_ef_query", "sql", $"SELECT {columns} FROM sys.objects;");

        result.IsError.ShouldBe(true);
        var text = string.Concat(result.Content.OfType<TextContentBlock>().Select(t => t.Text));
        text.ShouldContain("missing_column_1'");
        text.ShouldContain("more errors omitted");
        text.ShouldNotContain("missing_column_40");
    }
}
