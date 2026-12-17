using BrokenShop.Api.Data;
using Microsoft.EntityFrameworkCore;
using SqlAnalysis.Core.ExecutionPlan;
using SqlAnalysis.Core.Models;
using SqlAnalysis.Core.Tests;

namespace BrokenShop.Api.Tests;

/// <summary>Runs the sample's setup once on a throw-away database.</summary>
public sealed class SampleDatabaseFixture : IAsyncLifetime
{
    private TestDatabase? _database;

    public string? ConnectionString { get; private set; }

    public string SkipReason { get; private set; } = string.Empty;

    public static ShopContext Context(string connectionString) =>
        new(new DbContextOptionsBuilder<ShopContext>().UseSqlServer(connectionString).Options);

    public async ValueTask InitializeAsync()
    {
        var (master, skipReason) = await TestSqlServer.GetAsync();
        if (master is null)
        {
            SkipReason = skipReason;
            return;
        }

        _database = await TestDatabase.CreateAsync(master, "BrokenShopTests");
        try
        {
            await using var db = Context(_database.ConnectionString);
            await ShopDatabase.SetupAsync(db);
        }
        catch
        {
            await _database.DisposeAsync();
            throw;
        }

        ConnectionString = _database.ConnectionString;
    }

    public ValueTask DisposeAsync() => _database?.DisposeAsync() ?? ValueTask.CompletedTask;
}

public sealed class SampleDatabaseTests(SampleDatabaseFixture database) : IClassFixture<SampleDatabaseFixture>
{
    private string ConnectionString
    {
        get
        {
            Assert.SkipUnless(database.ConnectionString is not null, database.SkipReason);
            return database.ConnectionString!;
        }
    }

    [Fact]
    public async Task Setup_applies_every_migration_and_adds_the_sample_rows_once()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = SampleDatabaseFixture.Context(ConnectionString);

        await ShopDatabase.SetupAsync(db, ct); // A second run must not add rows again.

        (await db.Database.GetPendingMigrationsAsync(ct)).ShouldBeEmpty();
        (await db.Customers.CountAsync(ct)).ShouldBe(ShopDatabase.CustomerCount);
        (await db.Orders.CountAsync(ct)).ShouldBe(ShopDatabase.OrderCount);
        (await db.OrderLines.CountAsync(ct)).ShouldBe(ShopDatabase.OrderLineCount);
    }

    [Fact]
    public async Task Setup_succeeds_after_a_rolled_back_seed_used_up_identity_values()
    {
        _ = ConnectionString; // Skips without a server.
        var ct = TestContext.Current.CancellationToken;
        var (master, _) = await TestSqlServer.GetAsync();
        await using var scratch = await TestDatabase.CreateAsync(master!, "BrokenShopRetry");
        await using var db = SampleDatabaseFixture.Context(scratch.ConnectionString);
        await db.Database.MigrateAsync(ct);
        await using (var transaction = await db.Database.BeginTransactionAsync(ct))
        {
            await db.Database.ExecuteSqlRawAsync(
                "INSERT dbo.Customers (FullName, Email) VALUES (N'x', N'x'), (N'y', N'y');", ct);
            await transaction.RollbackAsync(ct);
        }

        await ShopDatabase.SetupAsync(db, ct);

        (await db.Orders.CountAsync(ct)).ShouldBe(ShopDatabase.OrderCount);
        (await db.Customers.MaxAsync(c => c.Id, ct)).ShouldBe(ShopDatabase.CustomerCount);
    }

    [Fact]
    public async Task Each_sample_query_shows_its_mistake_in_the_estimated_plan()
    {
        var plans = await PlansAsync();

        plans["orders-in-year"].Findings.ShouldContain(f => f.Kind == PlanFindingKind.IndexScan && f.Message.Contains("[Orders]"));
        plans["orders-with-status"].MissingIndexes.ShouldContain(
            i => i.Table == "[dbo].[Orders]" && i.KeyColumns.Contains("[Status]"));
        plans["customers-by-email"].Findings.ShouldContain(f => f.Kind == PlanFindingKind.IndexScan && f.Message.Contains("[Customers]"));
    }

    private async Task<Dictionary<string, PlanSummary>> PlansAsync()
    {
        var connectionString = ConnectionString;
        await using var db = SampleDatabaseFixture.Context(connectionString);
        var fetcher = new ShowPlanXmlFetcher(connectionString);
        var summarizer = new ShowPlanSummarizer();
        var plans = new Dictionary<string, PlanSummary>();
        foreach (var (name, sql) in ShopQueries.Samples(db))
        {
            plans[name] = summarizer.Summarize(await fetcher.FetchAsync(sql, TestContext.Current.CancellationToken));
        }

        return plans;
    }
}
