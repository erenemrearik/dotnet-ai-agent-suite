using ModelContextProtocol.Protocol;
using SqlAnalysis.Core.Tests;

namespace EfSqlGuard.Mcp.Tests;

/// <summary>End-to-end calls against the test SQL Server; skipped where there is none.</summary>
public sealed class SqlServerTests
{
    private static async Task<string> ServerAsync()
    {
        var (master, skipReason) = await TestSqlServer.GetAsync();
        Assert.SkipUnless(master is not null, skipReason);
        return master!;
    }

    [Fact]
    public async Task Returns_a_real_plan_summary()
    {
        var connectionString = await ServerAsync();
        await using var server = await InMemoryServer.StartAsync(new EfSqlGuardOptions { ConnectionString = connectionString });

        var result = await server.CallAsync(
            "analyze_ef_query", "sql", "DECLARE @type nvarchar(2) = N'U';\nSELECT name FROM sys.objects WHERE type = @type;");

        result.IsError.ShouldNotBe(true);
        result.Content.OfType<TextContentBlock>().ShouldHaveSingleItem().Text.ShouldContain("\"findings\"");
    }

    [Fact]
    public async Task Compile_errors_are_bounded()
    {
        var connectionString = await ServerAsync();
        await using var server = await InMemoryServer.StartAsync(new EfSqlGuardOptions { ConnectionString = connectionString });
        var columns = string.Join(", ", Enumerable.Range(1, 40).Select(i => $"missing_column_{i}"));

        var result = await server.CallAsync("analyze_ef_query", "sql", $"SELECT {columns} FROM sys.objects;");

        result.IsError.ShouldBe(true);
        var text = string.Concat(result.Content.OfType<TextContentBlock>().Select(t => t.Text));
        text.ShouldContain("missing_column_1'");
        text.ShouldContain("more errors omitted");
        text.ShouldNotContain("missing_column_40");
    }
}
