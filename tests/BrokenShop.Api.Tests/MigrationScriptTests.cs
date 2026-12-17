using BrokenShop.Api.Data;
using Microsoft.EntityFrameworkCore;
using SqlAnalysis.Core.ScriptDom;

namespace BrokenShop.Api.Tests;

/// <summary>
/// The sample's migrations, scripted the way <c>dotnet ef migrations script</c> does it. Scripting
/// needs no database, so these run everywhere.
/// </summary>
public sealed class MigrationScriptTests
{
    private static ShopContext Context() =>
        new(new DbContextOptionsBuilder<ShopContext>().UseSqlServer(ShopDatabase.DefaultConnectionString).Options);

    [Fact]
    public void The_initial_migration_is_safe()
    {
        using var db = Context();

        var result = new MigrationSafetyAnalyzer().Audit(ShopDatabase.Script(db, toMigration: "Initial"));

        result.Findings.ShouldBeEmpty(string.Join("; ", result.Findings.Select(f => $"{f.RuleId}: {f.Message}")));
        result.IsSafeForZeroDowntime.ShouldBeTrue();
    }

    [Fact]
    public void The_release_migration_trips_the_rules_the_sample_documents()
    {
        using var db = Context();

        var result = new MigrationSafetyAnalyzer().Audit(ShopDatabase.Script(db, fromMigration: "Initial"));

        result.IsSafeForZeroDowntime.ShouldBeFalse();
        result.Findings.Select(f => f.RuleId).Distinct().Order().ToList().ShouldBe(
            new List<string> { "ESG001", "ESG002", "ESG003", "ESG004", "ESG006" },
            customMessage: string.Join("; ", result.Findings.Select(f => $"{f.RuleId}: {f.Message}")));
    }
}
