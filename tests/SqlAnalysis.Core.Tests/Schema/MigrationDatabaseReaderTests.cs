using SqlAnalysis.Core.Schema;
using SqlAnalysis.Core.ScriptDom;
using SqlAnalysis.Core.Tests.ExecutionPlan;

namespace SqlAnalysis.Core.Tests.Schema;

public sealed class MigrationDatabaseReaderTests(SqlServerFixture server) : IClassFixture<SqlServerFixture>
{
    private Task<MigrationDatabase> ReadAsync(params string[] tables)
    {
        Assert.SkipUnless(server.ConnectionString is not null, server.SkipReason);
        return new MigrationDatabaseReader(server.ConnectionString!).ReadAsync(tables, TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Reads_columns_as_the_catalog_describes_them()
    {
        var database = await ReadAsync("Customers", "Nope");

        var customers = database.Tables.ShouldHaveSingleItem();
        customers.Schema.ShouldBe("shop");
        customers.IsPlainRowstore.ShouldBeTrue();
        customers.FindColumn("email", database.Collation).ShouldBe(
            new DatabaseColumn("Email", "nvarchar", 400, 0, 0, database.Collation, IsNullable: false, IsIndexed: true));
        customers.FindColumn("Id", database.Collation).ShouldNotBeNull().IsKey.ShouldBeTrue();
        customers.FindColumn("Deleted", database.Collation).ShouldNotBeNull().IsIndexed.ShouldBeFalse();
    }

    [Fact]
    public async Task Reads_only_indexes_that_can_support_a_foreign_key()
    {
        var database = await ReadAsync("Order Lines", "Customers");

        // The filtered indexes on ProductId and Email are left out.
        var lines = database.Tables.Single(t => t.Name == "Order Lines");
        lines.Indexes.Select(i => i.Name).Order(StringComparer.Ordinal)
            .ShouldBe(["IX_OrderLines_CustomerId", "IX_OrderLines_Qty", "PK_OrderLines"]);
        var primaryKey = lines.Indexes.Single(i => i.Name == "PK_OrderLines");
        primaryKey.IsConstraint.ShouldBeTrue();
        primaryKey.KeyColumns.ShouldBe(["OrderId", "LineNumber"]);
        database.Tables.Single(t => t.Name == "Customers").Indexes.ShouldHaveSingleItem().Name.ShouldBe("PK_Customers");
    }

    [Fact]
    public async Task Reads_the_edition_the_server_reports()
    {
        var database = await ReadAsync();

        var edition = await TestSqlServer.ScalarAsync<int>(server.ConnectionString!, "SELECT CONVERT(int, SERVERPROPERTY('EngineEdition'));");
        database.AddsConstantDefaultsInMetadata.ShouldBe(edition is 3 or 5 or 8);
        database.Collation.ShouldNotBeNullOrEmpty();
        database.Tables.ShouldBeEmpty();
    }

    [Fact]
    public async Task Returns_a_table_name_from_every_schema()
    {
        var database = await ReadAsync("Orders");

        database.Tables.Select(t => t.Schema).Order(StringComparer.Ordinal).ShouldBe(["dbo", "shop"]);
    }

    [Theory]
    [InlineData("Orders")] // One name, two schemas.
    [InlineData("Customers", "Products")]
    public async Task Reads_no_table_when_more_match_than_the_limit(params string[] tables)
    {
        Assert.SkipUnless(server.ConnectionString is not null, server.SkipReason);

        var database = await new MigrationDatabaseReader(server.ConnectionString!, maxTables: 1)
            .ReadAsync(tables, TestContext.Current.CancellationToken);

        database.TooManyTables.ShouldBeTrue();
        database.Tables.ShouldBeEmpty();
        database.Collation.ShouldNotBeNullOrEmpty();
    }

    [Fact]
    public async Task Names_are_data_not_sql()
    {
        var database = await ReadAsync("x') OR 1 = 1; --", new string('a', 129));

        database.Tables.ShouldBeEmpty();
    }

    [Fact]
    public async Task Real_facts_drop_a_metadata_only_widening()
    {
        const string sql = "ALTER TABLE [shop].[Customers] ALTER COLUMN [Email] nvarchar(300) NOT NULL;";
        var database = await ReadAsync([.. MigrationSafetyAnalyzer.FindAlteredTables(sql)]);
        var analyzer = new MigrationSafetyAnalyzer();

        analyzer.Audit(sql).Findings.ShouldHaveSingleItem().RuleId.ShouldBe("ESG003");
        analyzer.Audit(sql, new MigrationAuditOptions { Database = database }).IsSafeForZeroDowntime.ShouldBeTrue();
    }
}
