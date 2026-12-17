using Microsoft.Data.SqlClient;
using SqlAnalysis.Core.ExecutionPlan;
using SqlAnalysis.Core.Models;

namespace SqlAnalysis.Core.Tests.ExecutionPlan;

public sealed class ShowPlanXmlFetcherTests(SqlServerFixture server) : IClassFixture<SqlServerFixture>
{
    private ShowPlanXmlFetcher Fetcher()
    {
        Assert.SkipUnless(server.ConnectionString is not null, server.SkipReason);
        return new ShowPlanXmlFetcher(server.ConnectionString!);
    }

    [Fact]
    public async Task Returns_an_estimated_plan_that_summarises()
    {
        var plan = await Fetcher().FetchAsync("SELECT Id FROM dbo.EventLog WHERE Kind = 'k7';", TestContext.Current.CancellationToken);

        var summary = new ShowPlanSummarizer().Summarize(plan);
        var scan = summary.Findings.ShouldHaveSingleItem();
        scan.Kind.ShouldBe(PlanFindingKind.TableScan);
        scan.Severity.ShouldBe(Severity.Medium);
    }

    [Fact]
    public async Task Ef_core_declare_form_returns_the_select_plan()
    {
        var plan = await Fetcher().FetchAsync(
            "DECLARE @__customerId_0 int = 7;\nSELECT [o].[Id], [o].[Total] FROM [Orders] AS [o] WHERE [o].[CustomerId] = @__customerId_0;",
            TestContext.Current.CancellationToken);

        // Statement 1 is the DECLARE (no plan); the SELECT is statement 2.
        var summary = new ShowPlanSummarizer().Summarize(plan);
        summary.EstimatedSubtreeCost.ShouldBeGreaterThan(0);
        summary.Findings.ShouldNotBeEmpty();
        summary.Findings.ShouldAllBe(f => f.StatementId == 2, string.Join(" | ", summary.Findings.Select(f => f.Message)));
    }

    [Fact]
    public async Task Showplan_is_off_again_for_the_next_user_of_the_pooled_session()
    {
        await Fetcher().FetchAsync("SELECT COUNT(*) FROM dbo.EventLog;", TestContext.Current.CancellationToken);

        // With SHOWPLAN still on this would return plan XML instead of the count.
        (await server.CountEventLogRowsAsync()).ShouldBe(SqlServerFixture.EventLogRows);
    }

    [Fact]
    public async Task Showplan_is_off_again_after_a_compile_error()
    {
        var fetcher = Fetcher(); // Outside the assertion, so a skip is not caught as the wrong exception.

        await Should.ThrowAsync<SqlException>(() =>
            fetcher.FetchAsync("SELECT Missing FROM dbo.NoSuchTable;", TestContext.Current.CancellationToken));

        (await server.CountEventLogRowsAsync()).ShouldBe(SqlServerFixture.EventLogRows);
    }

    [Fact]
    public async Task Oversized_plans_are_refused_while_reading_and_the_session_stays_clean()
    {
        Assert.SkipUnless(server.ConnectionString is not null, server.SkipReason);
        var fetcher = new ShowPlanXmlFetcher(server.ConnectionString!, new ShowPlanFetchOptions { MaxPlanCharacters = 100 });

        await Should.ThrowAsync<InvalidOperationException>(() =>
            fetcher.FetchAsync("SELECT Id FROM dbo.EventLog WHERE Kind = 'k7';", TestContext.Current.CancellationToken));

        (await server.CountEventLogRowsAsync()).ShouldBe(SqlServerFixture.EventLogRows);
    }

    [Fact]
    public async Task Rejected_sql_never_reaches_the_server()
    {
        // The connection string points nowhere: validation must fail before any connection is opened.
        var fetcher = new ShowPlanXmlFetcher("Server=tcp:127.0.0.1,1;Connect Timeout=1;Integrated Security=true");

        var error = await Should.ThrowAsync<ArgumentException>(() =>
            fetcher.FetchAsync("DELETE FROM dbo.EventLog;", TestContext.Current.CancellationToken));
        error.ParamName.ShouldBe("sql");
    }

    [Fact]
    public async Task Data_is_unchanged_after_fetching_plans()
    {
        var fetcher = Fetcher();
        await fetcher.FetchAsync("SELECT TOP (1) Id FROM dbo.EventLog ORDER BY Id;", TestContext.Current.CancellationToken);
        await fetcher.FetchAsync("DECLARE @k varchar(20) = 'k1'; SELECT Id FROM dbo.EventLog WHERE Kind = @k;", TestContext.Current.CancellationToken);

        (await server.CountEventLogRowsAsync()).ShouldBe(SqlServerFixture.EventLogRows);
    }
}
