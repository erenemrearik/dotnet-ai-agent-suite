using SqlAnalysis.Core.Schema;
using SqlAnalysis.Core.Tests.ExecutionPlan;

namespace SqlAnalysis.Core.Tests.Schema;

public sealed class SchemaInspectorTests(SqlServerFixture server) : IClassFixture<SqlServerFixture>
{
    private SchemaInspector Inspector(SchemaInspectorOptions? options = null)
    {
        Assert.SkipUnless(server.ConnectionString is not null, server.SkipReason);
        return new SchemaInspector(server.ConnectionString!, options);
    }

    [Fact]
    public async Task Reports_indexes_row_count_and_filter()
    {
        var summary = await Inspector().InspectAsync(["shop.Customers"], TestContext.Current.CancellationToken);

        summary.NotFound.ShouldBeEmpty();
        summary.Truncated.ShouldBeFalse();
        var table = summary.Tables.ShouldHaveSingleItem();
        table.Name.ShouldBe("[shop].[Customers]");
        table.ApproximateRowCount.ShouldBe(3);
        table.IsHeap.ShouldBeFalse();

        table.Indexes.Count.ShouldBe(2);
        var primaryKey = table.Indexes[0];
        primaryKey.Name.ShouldBe("PK_Customers");
        primaryKey.Type.ShouldBe("CLUSTERED");
        primaryKey.IsPrimaryKey.ShouldBeTrue();
        primaryKey.KeyColumns.ShouldBe(["Id"]);

        var email = table.Indexes[1];
        email.IsUnique.ShouldBeTrue();
        email.IsFiltered.ShouldBeTrue();
        email.Filter.ShouldBe("([Deleted]=(0))"); // Visible here: the test login owns the database.
    }

    [Fact]
    public async Task Reports_key_order_includes_and_foreign_keys()
    {
        var summary = await Inspector().InspectAsync(["[shop].[Order Lines]"], TestContext.Current.CancellationToken);

        var table = summary.Tables.ShouldHaveSingleItem();
        table.Name.ShouldBe("[shop].[Order Lines]");

        var quantity = table.Indexes.Single(i => i.Name == "IX_OrderLines_Qty");
        quantity.KeyColumns.ShouldBe(["Qty DESC"]);
        quantity.IncludedColumns.ShouldBe(["ProductId"]);
        table.Indexes.Single(i => i.IsPrimaryKey).KeyColumns.ShouldBe(["OrderId", "LineNumber"]);

        var customers = table.ForeignKeys.Single(f => f.Name == "FK_OrderLines_Customers");
        customers.Columns.ShouldBe(["CustomerId"]);
        customers.ReferencedTable.ShouldBe("[shop].[Customers]");
        customers.ReferencedColumns.ShouldBe(["Id"]);
        customers.OnDelete.ShouldBe("CASCADE");
        customers.HasSupportingIndex.ShouldBeTrue();
        customers.IsTrusted.ShouldBeTrue();

        // ProductId is only an included column of IX_OrderLines_Qty, and the key of a filtered
        // index that misses rows with Qty <= 0: neither supports the foreign key.
        var products = table.ForeignKeys.Single(f => f.Name == "FK_OrderLines_Products");
        products.OnDelete.ShouldBe("NO_ACTION");
        products.HasSupportingIndex.ShouldBeFalse();
    }

    [Fact]
    public async Task Reports_the_column_of_xml_and_spatial_indexes()
    {
        var summary = await Inspector().InspectAsync(["shop.Documents"], TestContext.Current.CancellationToken);

        var indexes = summary.Tables.ShouldHaveSingleItem().Indexes;
        var xml = indexes.Single(i => i.Name == "PXML_Documents_Body");
        xml.Type.ShouldBe("XML");
        xml.KeyColumns.ShouldBe(["Body"]);
        var spatial = indexes.Single(i => i.Name == "SIX_Documents_Location");
        spatial.Type.ShouldBe("SPATIAL");
        spatial.KeyColumns.ShouldBe(["Location"]);
    }

    [Fact]
    public async Task Reports_heaps()
    {
        var summary = await Inspector().InspectAsync(["dbo.EventLog"], TestContext.Current.CancellationToken);

        var table = summary.Tables.ShouldHaveSingleItem();
        table.IsHeap.ShouldBeTrue();
        table.ApproximateRowCount.ShouldBe(SqlServerFixture.EventLogRows);
        table.Indexes.ShouldBeEmpty();
    }

    [Fact]
    public async Task Unqualified_names_match_every_schema_and_missing_names_are_listed()
    {
        var summary = await Inspector().InspectAsync(["Orders", "dbo.Nope"], TestContext.Current.CancellationToken);

        summary.Tables.Select(t => t.Name).ShouldBe(["[dbo].[Orders]", "[shop].[Orders]"]);
        summary.NotFound.ShouldBe(["dbo.Nope"]);
    }

    [Fact]
    public async Task A_table_requested_twice_is_reported_once()
    {
        var summary = await Inspector().InspectAsync(["shop.Customers", "[shop].[Customers]"], TestContext.Current.CancellationToken);

        summary.Tables.ShouldHaveSingleItem();
        summary.NotFound.ShouldBeEmpty();
    }

    [Fact]
    public async Task Caps_the_tables_an_unqualified_name_matches()
    {
        var summary = await Inspector(new SchemaInspectorOptions { MaxTables = 1 })
            .InspectAsync(["Orders"], TestContext.Current.CancellationToken);

        summary.Tables.ShouldHaveSingleItem().Name.ShouldBe("[dbo].[Orders]");
        summary.Truncated.ShouldBeTrue();
    }

    [Fact]
    public async Task Caps_foreign_keys_and_keeps_their_index_support()
    {
        var summary = await Inspector(new SchemaInspectorOptions { MaxForeignKeysPerTable = 1 })
            .InspectAsync(["shop.[Order Lines]"], TestContext.Current.CancellationToken);

        summary.Truncated.ShouldBeTrue();
        var foreignKey = summary.Tables.ShouldHaveSingleItem().ForeignKeys.ShouldHaveSingleItem();
        foreignKey.Name.ShouldBe("FK_OrderLines_Customers");
        foreignKey.HasSupportingIndex.ShouldBeTrue();
    }

    [Fact]
    public async Task Caps_long_filter_definitions()
    {
        var summary = await Inspector(new SchemaInspectorOptions { MaxFilterCharacters = 5 })
            .InspectAsync(["shop.Customers"], TestContext.Current.CancellationToken);

        summary.Truncated.ShouldBeTrue();
        summary.Tables.ShouldHaveSingleItem().Indexes.Single(i => i.IsFiltered).Filter.ShouldBe("([Del...");
    }

    [Fact]
    public async Task Caps_long_lists()
    {
        var summary = await Inspector(new SchemaInspectorOptions { MaxIndexesPerTable = 1, MaxColumns = 1 })
            .InspectAsync(["shop.[Order Lines]"], TestContext.Current.CancellationToken);

        summary.Truncated.ShouldBeTrue();
        var table = summary.Tables.ShouldHaveSingleItem();
        table.Indexes.ShouldHaveSingleItem().KeyColumns.ShouldBe(["OrderId"]);
    }
}
