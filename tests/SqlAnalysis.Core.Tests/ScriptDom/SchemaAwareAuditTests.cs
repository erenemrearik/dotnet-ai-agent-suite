using SqlAnalysis.Core.Models;
using SqlAnalysis.Core.Schema;
using SqlAnalysis.Core.ScriptDom;

namespace SqlAnalysis.Core.Tests.ScriptDom;

/// <summary>How facts about the existing database change the audit, without a server.</summary>
public sealed class SchemaAwareAuditTests
{
    private const string Collation = "Latin1_General_CI_AS";

    private static readonly DatabaseTable Orders = new(
        "dbo",
        "Orders",
        IsPlainRowstore: true,
        [
            new("Id", "int", 4, 10, 0, null, IsNullable: false, IsIndexed: true, IsKey: true),
            new("Name", "nvarchar", 200, 0, 0, Collation, IsNullable: false),
            new("Note", "nvarchar", 200, 0, 0, Collation, IsNullable: true),
            new("Code", "varchar", 50, 0, 0, "Latin1_General_BIN2", IsNullable: false),
            new("Sku", "nvarchar", 200, 0, 0, Collation, IsNullable: false, IsIndexed: true),
            new("Total", "decimal", 9, 18, 2, null, IsNullable: false),
            new("Qty", "int", 4, 10, 0, null, IsNullable: false),
            new("Body", "nvarchar", -1, 0, 0, Collation, IsNullable: false),
            new("Tag", "nvarchar", 200, 0, 0, Collation, IsNullable: false, IsSpecial: true),
            new("Alias", null, 200, 0, 0, Collation, IsNullable: false),
            new("CustomerId", "int", 4, 10, 0, null, IsNullable: false, IsIndexed: true),
        ],
        [
            new("PK_Orders", IsConstraint: true, ["Id"]),
            new("IX_Orders_CustomerId", IsConstraint: false, ["CustomerId", "Id"]),
            new("UQ_Orders_Sku", IsConstraint: true, ["Sku"]),
        ]);

    private static readonly MigrationDatabase Database = new(AddsConstantDefaultsInMetadata: true, Collation, [Orders]);

    private static List<MigrationFinding> Findings(string sql, string ruleId, MigrationDatabase? database = null)
    {
        var options = new MigrationAuditOptions { Database = database ?? Database };
        var findings = new MigrationSafetyAnalyzer().Audit(sql, options).Findings;
        findings.ShouldNotContain(
            f => f.RuleId == MigrationSafetyAnalyzer.ParseErrorRuleId && !f.Message.Contains("variable", StringComparison.OrdinalIgnoreCase),
            $"Test SQL must be analysable: {sql}");
        return findings.Where(f => f.RuleId == ruleId).ToList();
    }

    // ESG003 ---------------------------------------------------------------

    [Theory]
    [InlineData("ALTER TABLE [Orders] ALTER COLUMN [Name] nvarchar(200) NOT NULL;")]
    [InlineData("ALTER TABLE [dbo].[Orders] ALTER COLUMN [Name] nvarchar(4000) NOT NULL;")]
    [InlineData("ALTER TABLE [Orders] ALTER COLUMN [Name] nvarchar(100) NULL;")]
    [InlineData("ALTER TABLE [Orders] ALTER COLUMN [Name] nvarchar(200) NULL;")]
    [InlineData("ALTER TABLE [Orders] ALTER COLUMN [Name] nvarchar(200);")]
    [InlineData("ALTER TABLE [Orders] ALTER COLUMN [Note] nvarchar(200) NULL;")]
    [InlineData("ALTER TABLE [Orders] ALTER COLUMN [Sku] nvarchar(200) NOT NULL;")]
    [InlineData("ALTER TABLE [Orders] ALTER COLUMN [Code] varchar(100) COLLATE Latin1_General_BIN2 NOT NULL;")]
    [InlineData("ALTER TABLE [Orders] ALTER COLUMN [Total] decimal(18,2) NULL;")]
    [InlineData("ALTER TABLE [Orders] ALTER COLUMN [Qty] int NULL;")]
    [InlineData("ALTER TABLE [Orders] ALTER COLUMN [Body] nvarchar(max) NULL;")]
    [InlineData("ALTER TABLE [Orders] ALTER COLUMN [Qty] int NULL; ALTER TABLE [Orders] ALTER COLUMN [Name] nvarchar(200) NOT NULL;")]
    public void Metadata_only_changes_are_not_reported(string sql) => Findings(sql, "ESG003").ShouldBeEmpty();

    [Theory]
    [InlineData("ALTER TABLE [Orders] ALTER COLUMN [Name] nvarchar(50) NOT NULL;")]
    [InlineData("ALTER TABLE [Orders] ALTER COLUMN [Name] nvarchar(max) NOT NULL;")]
    [InlineData("ALTER TABLE [Orders] ALTER COLUMN [Name] varchar(200) NOT NULL;")]
    [InlineData("ALTER TABLE [Orders] ALTER COLUMN [Note] nvarchar(200) NOT NULL;")]
    [InlineData("ALTER TABLE [Orders] ALTER COLUMN [Note] nvarchar(200);")]
    [InlineData("ALTER TABLE [Orders] ALTER COLUMN [Code] varchar(100) NOT NULL;")] // Takes the database collation.
    [InlineData("ALTER TABLE [Orders] ALTER COLUMN [Sku] nvarchar(200) NULL;")] // Rebuilds the index.
    [InlineData("ALTER TABLE [Orders] ALTER COLUMN [Total] decimal(19,2) NOT NULL;")]
    [InlineData("ALTER TABLE [Orders] ALTER COLUMN [Qty] bigint NOT NULL;")]
    [InlineData("ALTER TABLE [Orders] ALTER COLUMN [Qty] int SPARSE NULL;")]
    [InlineData("ALTER TABLE [Orders] ALTER COLUMN [Body] nvarchar(200) NOT NULL;")]
    [InlineData("ALTER TABLE [Orders] ALTER COLUMN [Id] int NULL;")]
    [InlineData("ALTER TABLE [Orders] ALTER COLUMN [Tag] nvarchar(200) NOT NULL;")]
    [InlineData("ALTER TABLE [Orders] ALTER COLUMN [Alias] nvarchar(200) NOT NULL;")]
    [InlineData("ALTER TABLE [Orders] ALTER COLUMN [Missing] nvarchar(200) NOT NULL;")]
    [InlineData("ALTER TABLE [sales].[Orders] ALTER COLUMN [Name] nvarchar(200) NOT NULL;")]
    [InlineData("ALTER TABLE [Archive].[dbo].[Orders] ALTER COLUMN [Name] nvarchar(200) NOT NULL;")]
    public void Other_changes_are_still_reported(string sql) => Findings(sql, "ESG003").ShouldHaveSingleItem();

    [Theory]
    [InlineData("EXEC dbo.Prepare;")]
    [InlineData("EXEC(N'ALTER TABLE [Orders] DROP COLUMN [Old];');")]
    [InlineData("EXEC sp_rename N'[Orders].[Other]', N'Name', 'COLUMN';")]
    [InlineData("ALTER SCHEMA [dbo] TRANSFER [sales].[Orders];")]
    [InlineData("USE [Archive];")]
    [InlineData("DROP TABLE [Orders];")]
    [InlineData("IF 1 = 1 BEGIN EXEC dbo.Prepare; END;")]
    [InlineData("ALTER TABLE [Orders] DROP COLUMN [Old], [Name];")]
    public void Facts_do_not_survive_statements_that_may_change_them(string before) =>
        Findings($"{before}\nALTER TABLE [Orders] ALTER COLUMN [Name] nvarchar(200) NOT NULL;", "ESG003").ShouldHaveSingleItem();

    [Fact]
    public void An_index_added_first_makes_allowing_null_a_rebuild() =>
        Findings("CREATE INDEX [IX] ON [Orders] ([Qty]);\nALTER TABLE [Orders] ALTER COLUMN [Qty] int NULL;", "ESG003")
            .ShouldHaveSingleItem();

    [Fact]
    public void Only_the_first_change_of_a_column_is_compared_with_the_database() =>
        Findings("""
            ALTER TABLE [Orders] ALTER COLUMN [Name] nvarchar(400) NOT NULL;
            ALTER TABLE [Orders] ALTER COLUMN [Name] nvarchar(200) NOT NULL;
            """, "ESG003").ShouldHaveSingleItem().LineNumber.ShouldBe(2);

    [Theory]
    [InlineData("again: ALTER TABLE [Orders] ALTER COLUMN [Name] nvarchar(200) NOT NULL; IF 1 = 0 GOTO again;")]
    [InlineData("WHILE 1 = 0 BEGIN ALTER TABLE [Orders] ALTER COLUMN [Name] nvarchar(200) NOT NULL; EXEC dbo.Prepare; END;")]
    public void Facts_are_not_used_where_later_statements_can_run_first(string sql) =>
        Findings(sql, "ESG003").ShouldHaveSingleItem();

    [Fact]
    public void Ef_core_default_constraint_drop_keeps_the_facts() =>
        Findings("""
            DECLARE @var nvarchar(max);
            SELECT @var = QUOTENAME([d].[name])
            FROM [sys].[default_constraints] [d]
            INNER JOIN [sys].[columns] [c] ON [d].[parent_column_id] = [c].[column_id] AND [d].[parent_object_id] = [c].[object_id]
            WHERE ([d].[parent_object_id] = OBJECT_ID(N'[Orders]') AND [c].[name] = N'Name');
            IF @var IS NOT NULL EXEC(N'ALTER TABLE [Orders] DROP CONSTRAINT ' + @var + ';');
            ALTER TABLE [Orders] ALTER COLUMN [Name] nvarchar(200) NOT NULL;
            """, "ESG003").ShouldBeEmpty();

    [Fact]
    public void A_column_that_already_matches_is_reported_as_maybe_applied()
    {
        var finding = Findings("ALTER TABLE [Orders] ALTER COLUMN [Name] nvarchar(100) NOT NULL;", "ESG003").ShouldHaveSingleItem();

        finding.Severity.ShouldBe(Severity.Medium);
        finding.Message.ShouldContain("may already be applied");
    }

    [Fact]
    public void An_applied_migration_does_not_hide_possible_character_loss()
    {
        var finding = Findings(
            "ALTER TABLE [Orders] ALTER COLUMN [Code] varchar(50) COLLATE Latin1_General_BIN2 NOT NULL;", "ESG003").ShouldHaveSingleItem();

        finding.Severity.ShouldBe(Severity.High);
        finding.Message.ShouldContain("characters outside the code page are lost");
        finding.Message.ShouldContain("may already be applied");
    }

    [Theory]
    [InlineData("Resume", "Résumé")]
    [InlineData("Résumé", "Resume")]
    public void Names_that_may_be_equal_without_accents_count_as_one_column(string first, string second)
    {
        var table = Orders with { Columns = [new(second, "nvarchar", 100, 0, 0, Collation, IsNullable: false)] };
        var change = $"ALTER TABLE [Orders] ALTER COLUMN [{second}] nvarchar(100) NOT NULL;";
        var database = Database with { Tables = [table] };

        Findings(change, "ESG003", database).ShouldBeEmpty();
        Findings($"ALTER TABLE [Orders] ALTER COLUMN [{first}] nvarchar(400) NOT NULL;\n{change}", "ESG003", database)
            .ShouldContain(f => f.LineNumber == 2);
    }

    [Fact]
    public void Tables_that_differ_only_by_case_are_not_trusted()
    {
        var narrow = Orders with { Name = "orders", Columns = [Orders.FindColumn("Name", Collation)! with { MaxLength = 1000 }] };

        Findings("ALTER TABLE [orders] ALTER COLUMN [Name] nvarchar(200) NOT NULL;", "ESG003", Database with { Tables = [Orders, narrow] })
            .ShouldHaveSingleItem();
    }

    [Fact]
    public void Ambiguous_and_unusual_tables_are_not_trusted()
    {
        const string sql = "ALTER TABLE [Orders] ALTER COLUMN [Name] nvarchar(200) NOT NULL;";
        var twoSchemas = Database with { Tables = [Orders, Orders with { Schema = "sales" }] };
        var columnstore = Database with { Tables = [Orders with { IsPlainRowstore = false }] };

        Findings(sql, "ESG003", twoSchemas).ShouldHaveSingleItem();
        Findings(sql.Replace("[Orders]", "[sales].[Orders]", StringComparison.Ordinal), "ESG003", twoSchemas).ShouldBeEmpty();
        Findings(sql, "ESG003", columnstore).ShouldHaveSingleItem();
    }

    [Fact]
    public void Nested_dynamic_sql_gets_no_table_facts() =>
        Findings("EXEC(N'ALTER TABLE [Orders] ALTER COLUMN [Name] nvarchar(200) NOT NULL;');", "ESG003").ShouldHaveSingleItem();

    [Theory]
    [InlineData("Turkish_CI_AS", 1)]
    [InlineData("Azeri_Latin_100_CI_AS", 1)]
    [InlineData(null, 1)]
    [InlineData(Collation, 0)]
    public void Names_that_differ_by_the_case_of_i_match_only_where_i_has_one_upper_case(string? collation, int findings)
    {
        var column = new DatabaseColumn("Title", "nvarchar", 200, 0, 0, collation, IsNullable: false);
        var database = new MigrationDatabase(true, collation, [Orders with { Name = "Items", Columns = [column] }]);

        Findings("ALTER TABLE [Items] ALTER COLUMN [TITLE] nvarchar(200) NOT NULL;", "ESG003", database).Count.ShouldBe(findings);
        Findings("ALTER TABLE [items] ALTER COLUMN [Title] nvarchar(200) NOT NULL;", "ESG003", database).Count.ShouldBe(findings);
        Findings("ALTER TABLE [Items] ALTER COLUMN [Title] nvarchar(200) NOT NULL;", "ESG003", database).ShouldBeEmpty();
        Findings("ALTER TABLE [ITems] ALTER COLUMN [Title] nvarchar(200) NOT NULL;", "ESG003", database).ShouldBeEmpty();
        Findings("ALTER TABLE [Items] ALTER COLUMN [tiTLE] nvarchar(200) NOT NULL;", "ESG003", database).ShouldBeEmpty();
    }

    // ESG005 ---------------------------------------------------------------

    private const string CustomerForeignKey =
        "ALTER TABLE [Orders] ADD CONSTRAINT [FK] FOREIGN KEY ([CustomerId]) REFERENCES [Customers] ([Id]);";

    [Fact]
    public void An_existing_index_supports_a_new_foreign_key() => Findings(CustomerForeignKey, "ESG005").ShouldBeEmpty();

    [Theory]
    [InlineData("Turkish_CI_AS", "CustomerId", 0)]
    [InlineData("Turkish_CI_AS", "CUSTOMERID", 0)]
    [InlineData("Turkish_CI_AS", "customerid", 1)]
    [InlineData(Collation, "customerid", 0)]
    public void An_existing_index_is_found_by_the_name_the_collation_gives(string collation, string column, int findings) =>
        Findings(
            CustomerForeignKey.Replace("CustomerId", column, StringComparison.Ordinal),
            "ESG005",
            Database with { Collation = collation }).Count.ShouldBe(findings);

    [Theory]
    [InlineData("DROP INDEX [IX_Orders_CustomerId] ON [Orders];", "")]
    [InlineData("", "DROP INDEX [IX_Orders_CustomerId] ON [Orders];")]
    [InlineData("", "ALTER INDEX [IX_Orders_CustomerId] ON [Orders] DISABLE;")]
    [InlineData("", "ALTER INDEX ALL ON [Orders] DISABLE;")]
    [InlineData("", "CREATE INDEX [IX_Orders_CustomerId] ON [Orders] ([Qty]) WITH (DROP_EXISTING = ON);")]
    [InlineData("EXEC dbo.Prepare;", "")]
    [InlineData("", "EXEC dbo.Cleanup;")]
    [InlineData("", "DROP INDEX [dbo].[Orders].[IX_Orders_CustomerId];")]
    [InlineData("", "EXEC sp_rename N'[Orders].[IX_Orders_CustomerId]', N'IX_New', 'INDEX'; DROP INDEX [IX_New] ON [Orders];")]
    [InlineData("", "EXEC sp_rename N'[Orders]', N'Sales'; ALTER INDEX ALL ON [Sales] DISABLE;")]
    [InlineData("", "EXEC(N'DROP INDEX [IX_Orders_CustomerId] ON [Orders];');")]
    [InlineData("", "EXEC sp_executesql N'ALTER INDEX ALL ON [Orders] DISABLE;';")]
    [InlineData("", "EXEC(N'EXEC(N''DROP INDEX [IX_Orders_CustomerId] ON [Orders];'');');")]
    public void An_existing_index_the_script_removes_supports_nothing(string before, string after) =>
        Findings($"{before}\n{CustomerForeignKey}\n{after}", "ESG005").ShouldHaveSingleItem();

    [Theory]
    [InlineData("DROP INDEX [IX_Orders_CustomerId] ON [Invoices];")]
    [InlineData("ALTER INDEX ALL ON [Invoices] DISABLE;")]
    [InlineData("EXEC(N'UPDATE [Orders] SET [Qty] = 0;');")]
    [InlineData("EXEC(N'CREATE INDEX [IX_New] ON [Orders] ([Qty]) WHERE [Qty] > 0;');")]
    [InlineData("EXEC sp_rename N'[Orders].[IX_Orders_CustomerId]', N'IX_New', 'INDEX';")]
    [InlineData("EXEC sp_rename N'[Orders].[Qty]', N'Amount', 'COLUMN'; CREATE INDEX [IX_Amount] ON [Orders] ([Amount]);")]
    public void An_existing_index_other_statements_leave_alone_still_counts(string after) =>
        Findings($"{CustomerForeignKey}\n{after}", "ESG005").ShouldBeEmpty();

    [Fact]
    public void An_index_replaced_by_a_columnstore_supports_nothing() =>
        Findings($"{CustomerForeignKey}\nCREATE CLUSTERED COLUMNSTORE INDEX [IX_Orders_CustomerId] ON [Orders] WITH (DROP_EXISTING = ON);", "ESG005")
            .ShouldHaveSingleItem();

    [Theory]
    [InlineData("ALTER TABLE [Orders] ADD [customerid] int NULL REFERENCES [Customers] ([Id]);")]
    [InlineData("ALTER TABLE [Orders] ADD [customerid] int NULL, CONSTRAINT [FK] FOREIGN KEY ([customerid]) REFERENCES [Customers] ([Id]);")]
    [InlineData("ALTER TABLE [Orders] ADD [customerid] int NULL; ALTER TABLE [Orders] ADD FOREIGN KEY ([customerid]) REFERENCES [Customers] ([Id]);")]
    public void An_existing_index_does_not_cover_a_column_the_script_adds(string sql) =>
        Findings(sql, "ESG005").ShouldHaveSingleItem();

    [Fact]
    public void An_index_on_a_column_that_differs_only_by_case_is_not_trusted()
    {
        var twoColumns = Orders with { Columns = [.. Orders.Columns, Orders.FindColumn("CustomerId", Collation)! with { Name = "customerid" }] };

        Findings(CustomerForeignKey, "ESG005", Database with { Tables = [twoColumns] }).ShouldHaveSingleItem();
    }

    [Theory]
    [InlineData("[Id], [Qty]")]
    [InlineData("[Qty]")]
    public void An_existing_index_must_lead_with_the_foreign_key(string columns) =>
        Findings($"ALTER TABLE [Orders] ADD CONSTRAINT [FK] FOREIGN KEY ({columns}) REFERENCES [X] ({columns});", "ESG005")
            .ShouldHaveSingleItem();

    [Fact]
    public void A_unique_constraint_dropped_by_name_supports_nothing()
    {
        const string foreignKey = "ALTER TABLE [Orders] ADD CONSTRAINT [FK] FOREIGN KEY ([Sku]) REFERENCES [Products] ([Sku]);";

        Findings(foreignKey, "ESG005").ShouldBeEmpty();
        Findings($"{foreignKey}\nALTER TABLE [Orders] DROP CONSTRAINT [UQ_Orders_Sku];", "ESG005").ShouldHaveSingleItem();
    }

    [Fact]
    public void A_table_the_script_creates_does_not_use_facts_of_the_old_one() =>
        Findings("DROP TABLE [Orders]; CREATE TABLE [Orders] ([CustomerId] int NOT NULL REFERENCES [Customers] ([Id]));", "ESG005")
            .ShouldHaveSingleItem();

    // ESG008 ---------------------------------------------------------------

    [Fact]
    public void Constant_defaults_are_reported_only_on_editions_that_write_them()
    {
        const string sql = "ALTER TABLE [Orders] ADD [TrackingCode] nvarchar(64) NOT NULL DEFAULT N'';";
        var standard = Database with { AddsConstantDefaultsInMetadata = false };

        Findings(sql, "ESG008").ShouldBeEmpty();
        var finding = Findings(sql, "ESG008", standard).ShouldHaveSingleItem();
        finding.Severity.ShouldBe(Severity.Medium);
        finding.Message.ShouldContain("edition");
        Findings("ALTER TABLE [Orders] ADD [Flag] bit NULL DEFAULT 0;", "ESG008", standard).ShouldBeEmpty();
        Findings($"EXEC(N'{sql.Replace("'", "''", StringComparison.Ordinal)}');", "ESG008", standard).ShouldHaveSingleItem();
    }

    // Tables to read ------------------------------------------------------

    [Fact]
    public void Only_altered_tables_are_looked_up() =>
        MigrationSafetyAnalyzer.FindAlteredTables("""
            CREATE TABLE [New] ([Id] int NOT NULL);
            DROP TABLE [Old];
            ALTER TABLE [dbo].[Orders] ALTER COLUMN [Name] nvarchar(200) NOT NULL;
            ALTER TABLE [orders] ADD [Flag] bit NULL;
            ALTER TABLE #temp ADD [Flag] bit NULL;
            EXEC(N'ALTER TABLE [Nested] ADD [Flag] bit NOT NULL DEFAULT 0;');
            """).ShouldBe(["Orders", "orders", "Nested"], ignoreOrder: true);

    [Fact]
    public void Scripts_that_do_not_parse_look_nothing_up() =>
        MigrationSafetyAnalyzer.FindAlteredTables("ALTER TABLE [Orders] ADD COLUMN;").ShouldBeEmpty();
}
