using SqlAnalysis.Core.Models;
using SqlAnalysis.Core.ScriptDom;

namespace SqlAnalysis.Core.Tests.ScriptDom;

public sealed class MigrationRuleTests
{
    private static readonly MigrationSafetyAnalyzer Analyzer = new();

    // Fails on ESG000 so a negative test cannot pass just because its SQL did not parse.
    private static List<MigrationFinding> Findings(string sql, string ruleId, MigrationAuditOptions? options = null)
    {
        var findings = Analyzer.Audit(sql, options).Findings;
        findings.ShouldNotContain(f => f.RuleId == MigrationSafetyAnalyzer.ParseErrorRuleId, $"Test SQL must be analysable: {sql}");
        return findings.Where(f => f.RuleId == ruleId).ToList();
    }

    // ESG001 ---------------------------------------------------------------

    [Fact]
    public void Esg001_flags_not_null_column_without_default()
    {
        var findings = Findings("ALTER TABLE [Orders] ADD [TrackingCode] nvarchar(50) NOT NULL;", "ESG001");

        var finding = findings.ShouldHaveSingleItem();
        finding.Severity.ShouldBe(Severity.High);
        finding.LineNumber.ShouldBe(1);
        finding.Message.ShouldContain("TrackingCode");
        finding.Message.ShouldContain("Orders");
    }

    [Theory]
    [InlineData("ALTER TABLE [Orders] ADD [Code] nvarchar(50) NOT NULL DEFAULT N'';")]
    [InlineData("ALTER TABLE [Orders] ADD [Code] nvarchar(50) NOT NULL CONSTRAINT [DF_Code] DEFAULT N'';")]
    [InlineData("ALTER TABLE [Orders] ADD [Code] int NOT NULL, CONSTRAINT [DF_Code] DEFAULT 0 FOR [Code];")]
    [InlineData("ALTER TABLE [Orders] ADD [Code] nvarchar(50) NULL;")]
    [InlineData("ALTER TABLE [Orders] ADD [Code] nvarchar(50);")]
    [InlineData("ALTER TABLE [Orders] ADD [Seq] int IDENTITY(1,1) NOT NULL;")]
    [InlineData("ALTER TABLE [Orders] ADD [Total] AS ([Price] * [Qty]);")]
    public void Esg001_ignores_columns_that_fill_themselves_or_allow_null(string sql) =>
        Findings(sql, "ESG001").ShouldBeEmpty();

    [Fact]
    public void Esg001_ignores_tables_created_in_the_same_script()
    {
        const string sql = """
            CREATE TABLE [Invoices] ([Id] int NOT NULL PRIMARY KEY);
            ALTER TABLE [Invoices] ADD [Number] nvarchar(20) NOT NULL;
            """;

        Findings(sql, "ESG001").ShouldBeEmpty();
    }

    // ESG002 ---------------------------------------------------------------

    [Fact]
    public void Esg002_flags_drop_column_as_critical()
    {
        var finding = Findings("ALTER TABLE [dbo].[Customers] DROP COLUMN [LegacyCode];", "ESG002").ShouldHaveSingleItem();

        finding.Severity.ShouldBe(Severity.Critical);
        finding.Message.ShouldContain("LegacyCode");
        finding.Message.ShouldContain("dbo.Customers");
    }

    [Fact]
    public void Esg002_flags_each_dropped_table() =>
        Findings("DROP TABLE [AuditLog], [AuditLogArchive];", "ESG002").Count.ShouldBe(2);

    [Theory]
    [InlineData("DROP TABLE #staging;")]
    [InlineData("CREATE TABLE [Tmp] ([Id] int); DROP TABLE [Tmp];")]
    [InlineData("ALTER TABLE [Orders] DROP CONSTRAINT [FK_Orders_Customers];")]
    public void Esg002_ignores_scratch_tables_and_non_column_drops(string sql) =>
        Findings(sql, "ESG002").ShouldBeEmpty();

    // ESG003 ---------------------------------------------------------------

    [Fact]
    public void Esg003_flags_non_unicode_target_as_high()
    {
        var finding = Findings("ALTER TABLE [Customers] ALTER COLUMN [Name] varchar(100) NOT NULL;", "ESG003").ShouldHaveSingleItem();

        finding.Severity.ShouldBe(Severity.High);
        finding.Message.ShouldContain("Customers.Name");
    }

    [Fact]
    public void Esg003_flags_other_type_changes_as_medium() =>
        Findings("ALTER TABLE [Orders] ALTER COLUMN [Quantity] bigint NOT NULL;", "ESG003")
            .ShouldHaveSingleItem().Severity.ShouldBe(Severity.Medium);

    [Fact]
    public void Esg003_ignores_tables_created_in_the_same_script()
    {
        const string sql = """
            CREATE TABLE [Drafts] ([Id] int NOT NULL, [Title] nvarchar(50));
            ALTER TABLE [Drafts] ALTER COLUMN [Title] varchar(50);
            """;

        Findings(sql, "ESG003").ShouldBeEmpty();
    }

    // ESG004 ---------------------------------------------------------------

    [Theory]
    [InlineData("CREATE INDEX [IX_Orders_CustomerId] ON [Orders] ([CustomerId]);")]
    [InlineData("CREATE NONCLUSTERED INDEX [IX_Orders_CustomerId] ON [Orders] ([CustomerId]) WITH (ONLINE = OFF);")]
    public void Esg004_flags_offline_index_builds(string sql)
    {
        var finding = Findings(sql, "ESG004").ShouldHaveSingleItem();

        finding.Severity.ShouldBe(Severity.Medium);
        finding.Message.ShouldContain("IX_Orders_CustomerId");
    }

    [Theory]
    [InlineData("CREATE INDEX [IX_Orders_CustomerId] ON [Orders] ([CustomerId]) WITH (ONLINE = ON);")]
    [InlineData("CREATE INDEX [IX_Orders_CustomerId] ON [Orders] ([CustomerId]) WITH (ONLINE = ON, RESUMABLE = ON);")]
    [InlineData("CREATE TABLE [Tags] ([Id] int, [Name] nvarchar(50)); CREATE INDEX [IX_Tags_Name] ON [Tags] ([Name]);")]
    [InlineData("CREATE INDEX [IX_Tmp] ON #work ([Id]);")]
    public void Esg004_ignores_online_builds_and_new_tables(string sql) =>
        Findings(sql, "ESG004").ShouldBeEmpty();

    // ESG005 ---------------------------------------------------------------

    [Fact]
    public void Esg005_flags_foreign_key_without_index()
    {
        const string sql = """
            ALTER TABLE [Orders] ADD CONSTRAINT [FK_Orders_Customers]
                FOREIGN KEY ([CustomerId]) REFERENCES [Customers] ([Id]);
            """;

        var finding = Findings(sql, "ESG005").ShouldHaveSingleItem();
        finding.Message.ShouldContain("FK_Orders_Customers");
        finding.Message.ShouldContain("customerid");
    }

    [Fact]
    public void Esg005_accepts_index_created_in_same_script_with_columns_in_any_order()
    {
        const string sql = """
            CREATE INDEX [IX_Lines] ON [OrderLines] ([ProductId], [OrderId], [Quantity]) WITH (ONLINE = ON);
            ALTER TABLE [OrderLines] ADD CONSTRAINT [FK_Lines] FOREIGN KEY ([OrderId], [ProductId])
                REFERENCES [OrderProducts] ([OrderId], [ProductId]);
            """;

        Findings(sql, "ESG005").ShouldBeEmpty();
    }

    [Fact]
    public void Esg005_rejects_index_where_fk_column_is_not_leading()
    {
        const string sql = """
            CREATE INDEX [IX_Orders_Date] ON [Orders] ([OrderDate], [CustomerId]) WITH (ONLINE = ON);
            ALTER TABLE [Orders] ADD CONSTRAINT [FK_Orders_Customers] FOREIGN KEY ([CustomerId]) REFERENCES [Customers] ([Id]);
            """;

        Findings(sql, "ESG005").ShouldHaveSingleItem();
    }

    [Fact]
    public void Esg005_checks_foreign_keys_declared_in_create_table()
    {
        const string sql = """
            CREATE TABLE [Payments] (
                [Id] int NOT NULL CONSTRAINT [PK_Payments] PRIMARY KEY,
                [OrderId] int NOT NULL CONSTRAINT [FK_Payments_Orders] REFERENCES [Orders] ([Id]),
                [InvoiceId] int NOT NULL,
                CONSTRAINT [FK_Payments_Invoices] FOREIGN KEY ([InvoiceId]) REFERENCES [Invoices] ([Id])
            );
            CREATE INDEX [IX_Payments_InvoiceId] ON [Payments] ([InvoiceId]);
            """;

        Findings(sql, "ESG005").ShouldHaveSingleItem().Message.ShouldContain("FK_Payments_Orders");
    }

    [Fact]
    public void Esg005_treats_primary_key_as_supporting_index()
    {
        const string sql = """
            CREATE TABLE [CustomerProfiles] (
                [CustomerId] int NOT NULL,
                CONSTRAINT [PK_CustomerProfiles] PRIMARY KEY ([CustomerId]),
                CONSTRAINT [FK_Profiles_Customers] FOREIGN KEY ([CustomerId]) REFERENCES [Customers] ([Id])
            );
            """;

        Findings(sql, "ESG005").ShouldBeEmpty();
    }

    // ESG006 ---------------------------------------------------------------

    [Fact]
    public void Esg006_flags_unbatched_update_inside_transaction()
    {
        const string sql = """
            BEGIN TRANSACTION;
            UPDATE [Orders] SET [Status] = 2 WHERE [Status] = 1;
            COMMIT;
            """;

        var finding = Findings(sql, "ESG006").ShouldHaveSingleItem();
        finding.LineNumber.ShouldBe(2);
        finding.Message.ShouldStartWith("UPDATE on 'Orders'");
    }

    [Fact]
    public void Esg006_flags_unbatched_delete_inside_transaction()
    {
        const string sql = """
            BEGIN TRAN;
            DELETE FROM [AuditLog] WHERE [CreatedAt] < '2020-01-01';
            COMMIT TRAN;
            """;

        Findings(sql, "ESG006").ShouldHaveSingleItem().Message.ShouldStartWith("DELETE");
    }

    [Theory]
    [InlineData("UPDATE [Orders] SET [Status] = 2;")]
    [InlineData("BEGIN TRANSACTION; UPDATE TOP (5000) [Orders] SET [Status] = 2; COMMIT;")]
    [InlineData("BEGIN TRANSACTION; COMMIT; UPDATE [Orders] SET [Status] = 2;")]
    [InlineData("BEGIN TRANSACTION; UPDATE #work SET [Done] = 1; COMMIT;")]
    [InlineData("BEGIN TRANSACTION; DELETE FROM @ids; COMMIT;")]
    public void Esg006_ignores_batched_or_non_transactional_dml(string sql) =>
        Findings(sql, "ESG006").ShouldBeEmpty();

    [Fact]
    public void Esg006_ignores_dml_on_a_table_the_script_created()
    {
        const string sql = """
            BEGIN TRANSACTION;
            CREATE TABLE [Settings] ([Key] nvarchar(50) NOT NULL PRIMARY KEY, [Value] nvarchar(200) NULL);
            INSERT INTO [Settings] ([Key], [Value]) VALUES (N'Theme', N'Light');
            UPDATE [Settings] SET [Value] = N'Dark';
            DELETE FROM [Settings] WHERE [Key] = N'Old';
            COMMIT;
            """;

        Findings(sql, "ESG006").ShouldBeEmpty();
    }

    [Theory]
    [InlineData("BEGIN TRANSACTION; UPDATE [Settings] SET [Value] = 1; CREATE TABLE [Settings] ([Value] int NULL); COMMIT;")]
    [InlineData("BEGIN TRANSACTION; IF 1 = 1 CREATE TABLE [Settings] ([Value] int NULL); UPDATE [Settings] SET [Value] = 1; COMMIT;")]
    [InlineData("BEGIN TRANSACTION; CREATE TABLE [Settings] ([Value] int NULL); UPDATE [Archive].[dbo].[Settings] SET [Value] = 1; COMMIT;")]
    [InlineData("BEGIN TRANSACTION; CREATE TABLE [Settings] ([Value] int NULL); USE [Other]; UPDATE [Settings] SET [Value] = 1; COMMIT;")]
    [InlineData("BEGIN TRANSACTION; CREATE TABLE [o] ([Id] int NULL); UPDATE [o] SET [Status] = 1 FROM [dbo].[Orders] AS [o]; COMMIT;")]
    [InlineData("BEGIN TRANSACTION; CREATE TABLE [o] ([Id] int NULL); DELETE [o] FROM [dbo].[Orders] AS [o] WHERE [o].[Status] = 0; COMMIT;")]
    [InlineData("BEGIN TRY CREATE TABLE [Settings] ([Value] int NULL); END TRY BEGIN CATCH END CATCH; BEGIN TRANSACTION; UPDATE [Settings] SET [Value] = 1; COMMIT;")]
    [InlineData("BEGIN TRANSACTION; CREATE TABLE [o] ([Id] int NULL); WITH [o] AS (SELECT [Id] FROM [dbo].[Orders]) DELETE FROM [o]; COMMIT;")]
    [InlineData("BEGIN TRANSACTION; DROP TABLE [Settings]; CREATE TABLE [Settings] ([Value] int NULL); ROLLBACK; BEGIN TRANSACTION; UPDATE [Settings] SET [Value] = 1; COMMIT;")]
    [InlineData("BEGIN TRANSACTION; SAVE TRANSACTION s1; CREATE TABLE [Settings] ([Value] int NULL); ROLLBACK TRANSACTION s1; UPDATE [Settings] SET [Value] = 1; COMMIT;")]
    [InlineData("CREATE TABLE [Settings] ([Value] int NULL); BEGIN TRANSACTION; DELETE FROM [dbo].[Settings]; COMMIT;")]
    [InlineData("CREATE TABLE [Staging] ([Id] int NULL); DROP TABLE [Staging]; EXEC sp_rename N'Orders', N'Staging'; BEGIN TRANSACTION; UPDATE [Staging] SET [Id] = 1; COMMIT;")]
    [InlineData("CREATE TABLE [Staging] ([Id] int NULL); EXEC sp_rename N'Staging', N'Old'; EXEC sp_rename N'Orders', N'Staging'; BEGIN TRANSACTION; UPDATE [Staging] SET [Id] = 1; COMMIT;")]
    [InlineData("BEGIN TRANSACTION; SAVE TRANSACTION s; DROP TABLE [T]; CREATE TABLE [T] ([Id] int NULL); SAVE TRANSACTION S; ROLLBACK TRANSACTION s; UPDATE [T] SET [Id] = 1; COMMIT;")]
    [InlineData("BEGIN TRANSACTION; SAVE TRANSACTION s; DROP TABLE [T]; CREATE TABLE [T] ([Id] int NULL); IF 1 = 0 SAVE TRANSACTION s; ROLLBACK TRANSACTION s; UPDATE [T] SET [Id] = 1; COMMIT;")]
    [InlineData("BEGIN TRANSACTION; IF 1 = 1 BEGIN GOTO existing; CREATE TABLE [T] ([Id] int NULL); existing: DELETE FROM [T]; END; COMMIT;")]
    [InlineData("CREATE TABLE [dbo].[orders] ([Id] int NULL); BEGIN TRANSACTION; DELETE FROM [dbo].[Orders]; COMMIT;")]
    [InlineData("CREATE TABLE [Sales].[dbo].[Orders] ([Id] int NULL); BEGIN TRANSACTION; DELETE FROM [sales].[dbo].[Orders]; COMMIT;")]
    [InlineData("CREATE TABLE [T] ([Id] int NULL); DROP TABLE [sales].[T]; BEGIN TRANSACTION; DELETE FROM [T]; COMMIT;")]
    [InlineData("CREATE TABLE [Settings] ([Id] int NULL); EXECUTE AS USER = N'tenant'; BEGIN TRANSACTION; UPDATE [Settings] SET [Id] = 1; COMMIT;")]
    [InlineData("BEGIN TRANSACTION; CREATE TABLE [staging].[Orders] ([Id] int NULL); ALTER SCHEMA [archive] TRANSFER [staging].[Orders]; ALTER SCHEMA [staging] TRANSFER [dbo].[Orders]; DELETE FROM [staging].[Orders]; COMMIT;")]
    [InlineData("BEGIN TRANSACTION; DROP TABLE [T]; CREATE TABLE [T] ([Id] int NULL); IF 1 = 0 BEGIN COMMIT; BEGIN TRANSACTION; END; ROLLBACK; BEGIN TRANSACTION; DELETE FROM [T]; COMMIT;")]
    [InlineData("BEGIN TRANSACTION; INSERT INTO [Archive] ([Id]) SELECT [d].[Id] FROM (DELETE FROM [Orders] OUTPUT [deleted].[Id]) AS [d]; COMMIT;")]
    public void Esg006_still_flags_tables_the_script_did_not_create_first(string sql) =>
        Findings(sql, "ESG006").ShouldHaveSingleItem();

    [Theory]
    [InlineData("BEGIN TRY CREATE TABLE [Scratch] ([Id] int NULL); END TRY BEGIN CATCH END CATCH; DROP TABLE [Scratch];")]
    [InlineData("BEGIN TRY SELECT 1; END TRY BEGIN CATCH CREATE TABLE [Scratch] ([Id] int NULL); END CATCH; DROP TABLE [Scratch];")]
    public void A_table_created_inside_try_or_catch_is_not_trusted_after_it(string sql) =>
        Findings(sql, "ESG002").ShouldHaveSingleItem();

    [Theory]
    [InlineData("BEGIN TRY CREATE TABLE [Scratch] ([Id] int NULL); DROP TABLE [Scratch]; END TRY BEGIN CATCH THROW; END CATCH;")]
    [InlineData("IF NOT EXISTS (SELECT 1 FROM [__EFMigrationsHistory]) BEGIN CREATE TABLE [Scratch] ([Id] int NULL); DROP TABLE [Scratch]; END;")]
    [InlineData("IF 1 = 0 BEGIN CREATE TABLE [Scratch] ([Id] int NULL); END; CREATE TABLE [Scratch] ([Id] int NULL); DROP TABLE [Scratch];")]
    [InlineData("CREATE TABLE [Scratch] ([Id] int NULL); DROP TABLE [Scratch]; CREATE TABLE [Scratch] ([Id] int NULL); DROP TABLE [Scratch];")]
    public void A_table_the_script_certainly_created_can_be_dropped(string sql) =>
        Findings(sql, "ESG002").ShouldBeEmpty();

    [Theory]
    [InlineData("BEGIN TRANSACTION; CREATE TABLE [Scratch] ([Id] int NULL); ROLLBACK; DROP TABLE [Scratch];")]
    [InlineData("CREATE TABLE [Scratch] ([Id] int NULL); DROP TABLE [dbo].[Scratch];")]
    [InlineData("CREATE TABLE [dbo].[Scratch] ([Id] int NULL); DROP TABLE [Scratch];")]
    [InlineData("CREATE TABLE [Scratch] ([Id] int NULL); DROP TABLE [Scratch]; DROP TABLE [Scratch];")]
    [InlineData("CREATE TABLE [Scratch] ([Id] int NULL); DROP TABLE [scratch];")]
    // Any ROLLBACK may undo a creation; such scripts trust none (EF Core scripts never roll back).
    [InlineData("CREATE TABLE [Scratch] ([Id] int NULL); BEGIN TRANSACTION; SELECT 1; ROLLBACK; DROP TABLE [Scratch];")]
    [InlineData("BEGIN TRANSACTION; CREATE TABLE [Scratch] ([Id] int NULL); SAVE TRANSACTION s1; SELECT 1; ROLLBACK TRANSACTION s1; DROP TABLE [Scratch]; COMMIT;")]
    [InlineData("BEGIN TRANSACTION; CREATE TABLE [Scratch] ([Id] int NULL); DROP TABLE [Scratch]; ROLLBACK;")]
    public void A_rolled_back_or_differently_written_table_is_not_trusted(string sql) =>
        Findings(sql, "ESG002").ShouldHaveSingleItem();

    [Fact]
    public void A_rollback_in_catch_does_not_hide_the_index_created_in_try()
    {
        const string sql = """
            BEGIN TRY
                BEGIN TRANSACTION;
                CREATE INDEX [IX_Orders_WarehouseId] ON [Orders] ([WarehouseId]) WITH (ONLINE = ON);
                ALTER TABLE [Orders] ADD CONSTRAINT [FK_Orders_Warehouses] FOREIGN KEY ([WarehouseId]) REFERENCES [Warehouses] ([Id]);
                COMMIT;
            END TRY
            BEGIN CATCH
                ROLLBACK;
                THROW;
            END CATCH;
            """;

        Findings(sql, "ESG005").ShouldBeEmpty();
    }

    [Fact]
    public void An_index_created_before_the_transaction_survives_its_rollback()
    {
        const string sql = """
            CREATE INDEX [IX_Orders_WarehouseId] ON [Orders] ([WarehouseId]) WITH (ONLINE = ON);
            BEGIN TRANSACTION;
            SELECT 1;
            ROLLBACK;
            ALTER TABLE [Orders] ADD CONSTRAINT [FK_Orders_Warehouses] FOREIGN KEY ([WarehouseId]) REFERENCES [Warehouses] ([Id]);
            """;

        Findings(sql, "ESG005").ShouldBeEmpty();
    }

    [Theory]
    [InlineData("IF 1 = 1 BEGIN CREATE TABLE [sales].[T] ([Id] int NULL); INSERT INTO [T] VALUES (1); ALTER TABLE [sales].[T] ADD [Required] int NOT NULL; END;")]
    [InlineData("CREATE TABLE [T] ([Id] int NULL); ALTER TABLE [Old] SWITCH TO [T]; ALTER TABLE [T] ADD [Required] int NOT NULL;")]
    [InlineData("IF 1 = 1 BEGIN CREATE TABLE [T] ([Id] int NULL); WITH [c] AS (SELECT [Id] FROM [T]) INSERT INTO [c] VALUES (1); ALTER TABLE [T] ADD [Required] int NOT NULL; END;")]
    public void A_created_table_written_through_another_name_or_switch_is_not_empty(string sql) =>
        Findings(sql, "ESG001").ShouldHaveSingleItem();

    [Fact]
    public void Esg006_assumes_transaction_when_configured()
    {
        var options = new MigrationAuditOptions { AssumeImplicitTransaction = true };

        Findings("UPDATE [Orders] SET [Status] = 2;", "ESG006", options).ShouldHaveSingleItem();
    }

    [Fact]
    public void Esg006_finds_dml_nested_in_if_blocks()
    {
        const string sql = """
            BEGIN TRANSACTION;
            IF NOT EXISTS (SELECT * FROM [__EFMigrationsHistory] WHERE [MigrationId] = N'20261201_Backfill')
            BEGIN
                UPDATE [Orders] SET [Region] = N'TR';
            END;
            COMMIT;
            """;

        Findings(sql, "ESG006").ShouldHaveSingleItem().LineNumber.ShouldBe(4);
    }

    // Statement order and table population --------------------------------

    [Fact]
    public void Drop_before_recreate_is_still_flagged()
    {
        const string sql = """
            DROP TABLE [dbo].[Orders];
            GO
            CREATE TABLE [dbo].[Orders] ([Id] int NOT NULL);
            """;

        Findings(sql, "ESG002").ShouldHaveSingleItem();
    }

    [Fact]
    public void Table_created_then_filled_is_no_longer_treated_as_empty()
    {
        const string sql = """
            CREATE TABLE [Codes] ([Id] int NOT NULL);
            INSERT INTO [Codes] ([Id]) VALUES (1);
            ALTER TABLE [Codes] ADD [Value] int NOT NULL;
            """;

        Findings(sql, "ESG001").ShouldHaveSingleItem();
    }

    [Fact]
    public void Conditionally_created_table_is_not_assumed_new()
    {
        const string sql = """
            IF OBJECT_ID(N'[Orders]') IS NULL
                CREATE TABLE [Orders] ([Id] int NOT NULL);
            CREATE INDEX [IX_Orders_Id] ON [Orders] ([Id]);
            """;

        Findings(sql, "ESG004").ShouldHaveSingleItem();
    }

    [Fact]
    public void Stored_module_bodies_are_not_analysed_as_executed_sql()
    {
        const string sql = """
            CREATE PROCEDURE [dbo].[Cleanup] AS
            BEGIN
                DROP TABLE [dbo].[Archive];
                ALTER TABLE [dbo].[Orders] DROP COLUMN [Notes];
            END;
            """;

        Analyzer.Audit(sql).Findings.ShouldBeEmpty();
    }

    // Rule-specific regressions --------------------------------------------

    [Theory]
    [InlineData("ALTER TABLE [Orders] ADD [Version] rowversion NOT NULL;")]
    [InlineData("ALTER TABLE [Orders] ADD [Version] timestamp NOT NULL;")]
    public void Esg001_ignores_rowversion_columns(string sql) =>
        Findings(sql, "ESG001").ShouldBeEmpty();

    [Fact]
    public void Esg005_checks_inline_foreign_keys_added_by_alter_table() =>
        Findings("ALTER TABLE [Orders] ADD [CustomerId] int NULL REFERENCES [Customers] ([Id]);", "ESG005")
            .ShouldHaveSingleItem().Message.ShouldContain("customerid");

    [Fact]
    public void Esg005_does_not_accept_filtered_index()
    {
        const string sql = """
            CREATE INDEX [IX_Orders_Active] ON [Orders] ([CustomerId]) WHERE [IsActive] = 1 WITH (ONLINE = ON);
            ALTER TABLE [Orders] ADD CONSTRAINT [FK_Orders_Customers] FOREIGN KEY ([CustomerId]) REFERENCES [Customers] ([Id]);
            """;

        Findings(sql, "ESG005").ShouldHaveSingleItem();
    }

    [Fact]
    public void Esg006_rollback_to_savepoint_keeps_transaction_open()
    {
        const string sql = """
            BEGIN TRAN;
            SAVE TRAN [BeforeBackfill];
            ROLLBACK TRAN [BeforeBackfill];
            UPDATE [Orders] SET [Status] = 2;
            COMMIT;
            """;

        Findings(sql, "ESG006").ShouldHaveSingleItem().LineNumber.ShouldBe(4);
    }

    [Fact]
    public void Esg006_full_rollback_ends_transaction() =>
        Findings("BEGIN TRAN; ROLLBACK; UPDATE [Orders] SET [Status] = 2;", "ESG006").ShouldBeEmpty();

    [Fact]
    public void Esg006_top_percent_is_not_batching() =>
        Findings("BEGIN TRAN; DELETE TOP (100) PERCENT FROM [AuditLog]; COMMIT;", "ESG006").ShouldHaveSingleItem();

    [Fact]
    public void Esg006_conditional_rollback_does_not_hide_dml_on_the_other_branch()
    {
        const string sql = """
            DECLARE @cancel bit = 0;
            BEGIN TRAN;
            IF @cancel = 1
                ROLLBACK;
            ELSE
                UPDATE [Orders] SET [Status] = 2;
            COMMIT;
            """;

        Findings(sql, "ESG006").ShouldHaveSingleItem().LineNumber.ShouldBe(6);
    }

    // Second review round: identity, idempotent scripts, writes and index drops ------

    [Fact]
    public void Table_created_inside_idempotent_migration_guard_is_not_assumed_new()
    {
        const string sql = """
            IF NOT EXISTS (SELECT * FROM [__EFMigrationsHistory] WHERE [MigrationId] = N'1_AddCodes')
            BEGIN
                CREATE TABLE [Codes] ([Id] int NOT NULL);
            END;
            GO
            IF NOT EXISTS (SELECT * FROM [__EFMigrationsHistory] WHERE [MigrationId] = N'2_AddValue')
            BEGIN
                ALTER TABLE [Codes] ADD [Value] int NOT NULL;
            END;
            """;

        Findings(sql, "ESG001").ShouldHaveSingleItem();
    }

    [Fact]
    public void Database_qualified_table_is_not_confused_with_local_table()
    {
        const string sql = """
            CREATE TABLE [dbo].[Orders] ([Id] int NOT NULL);
            DROP TABLE [Archive].[dbo].[Orders];
            """;

        Findings(sql, "ESG002").ShouldHaveSingleItem().Message.ShouldContain("Orders");
    }

    [Fact]
    public void Output_into_counts_as_writing_rows()
    {
        const string sql = """
            CREATE TABLE [Changes] ([Id] int NOT NULL);
            DELETE FROM [Orders] OUTPUT deleted.[Id] INTO [Changes] ([Id]) WHERE [Status] = 9;
            ALTER TABLE [Changes] ADD [Reason] int NOT NULL;
            """;

        Findings(sql, "ESG001").ShouldHaveSingleItem();
    }

    [Theory]
    [InlineData("DROP INDEX [IX_Lines_OrderId] ON [Lines];")]
    [InlineData("DROP INDEX [Lines].[IX_Lines_OrderId];")]
    public void Esg005_ignores_indexes_dropped_later_in_the_script(string dropIndex)
    {
        var sql = $"""
            CREATE TABLE [Lines] ([Id] int NOT NULL, [OrderId] int NOT NULL);
            CREATE INDEX [IX_Lines_OrderId] ON [Lines] ([OrderId]);
            {dropIndex}
            ALTER TABLE [Lines] ADD CONSTRAINT [FK_Lines_Orders] FOREIGN KEY ([OrderId]) REFERENCES [Orders] ([Id]);
            """;

        Findings(sql, "ESG005").ShouldHaveSingleItem();
    }

    // Third review round: database context, unknown writes, control flow ---------

    [Fact]
    public void Use_statement_invalidates_table_facts()
    {
        const string sql = """
            USE [Staging];
            CREATE TABLE [dbo].[Orders] ([Id] int NOT NULL);
            USE [Production];
            DROP TABLE [dbo].[Orders];
            """;

        Findings(sql, "ESG002").ShouldHaveSingleItem();
    }

    [Theory]
    [InlineData("EXEC(N'INSERT INTO [T] VALUES (1);');")]
    [InlineData("EXEC [dbo].[SeedT];")]
    public void Exec_counts_as_a_possible_write(string exec)
    {
        var sql = $"""
            CREATE TABLE [T] ([Id] int NOT NULL);
            {exec}
            ALTER TABLE [T] ADD [Code] int NOT NULL;
            """;

        Findings(sql, "ESG001").ShouldHaveSingleItem().LineNumber.ShouldBe(3);
    }

    [Theory]
    [InlineData("ALTER TABLE [Orders] ADD [Code] int NOT NULL DEFAULT NULL;")]
    [InlineData("ALTER TABLE [Orders] ADD [Code] int NOT NULL DEFAULT (NULL);")]
    [InlineData("ALTER TABLE [Orders] ADD [Code] int NOT NULL, CONSTRAINT [DF_Code] DEFAULT NULL FOR [Code];")]
    public void Esg001_null_default_does_not_fill_rows(string sql) =>
        Findings(sql, "ESG001").ShouldHaveSingleItem();

    [Fact]
    public void Esg005_index_in_a_branch_that_may_not_run_does_not_cover_fk()
    {
        const string sql = """
            CREATE TABLE [Lines] ([Id] int NOT NULL, [OrderId] int NOT NULL);
            IF 1 = 0
                CREATE INDEX [IX_Lines_OrderId] ON [Lines] ([OrderId]);
            ALTER TABLE [Lines] ADD CONSTRAINT [FK_Lines_Orders] FOREIGN KEY ([OrderId]) REFERENCES [Orders] ([Id]);
            """;

        Findings(sql, "ESG005").ShouldHaveSingleItem();
    }

    [Fact]
    public void Esg005_index_in_the_same_idempotent_migration_block_covers_fk()
    {
        const string sql = """
            IF NOT EXISTS (SELECT * FROM [__EFMigrationsHistory] WHERE [MigrationId] = N'3_Lines')
            BEGIN
                CREATE INDEX [IX_Lines_OrderId] ON [Lines] ([OrderId]) WITH (ONLINE = ON);
                ALTER TABLE [Lines] ADD CONSTRAINT [FK_Lines_Orders] FOREIGN KEY ([OrderId]) REFERENCES [Orders] ([Id]);
            END;
            """;

        Findings(sql, "ESG005").ShouldBeEmpty();
    }

    [Theory]
    [InlineData("ALTER INDEX [IX_Lines_OrderId] ON [Lines] DISABLE;")]
    [InlineData("ALTER INDEX ALL ON [Lines] DISABLE;")]
    public void Esg005_disabled_index_does_not_cover_fk(string disable)
    {
        var sql = $"""
            CREATE TABLE [Lines] ([Id] int NOT NULL, [OrderId] int NOT NULL);
            CREATE INDEX [IX_Lines_OrderId] ON [Lines] ([OrderId]);
            {disable}
            ALTER TABLE [Lines] ADD CONSTRAINT [FK_Lines_Orders] FOREIGN KEY ([OrderId]) REFERENCES [Orders] ([Id]);
            """;

        Findings(sql, "ESG005").ShouldHaveSingleItem();
    }

    [Fact]
    public void Esg006_loop_that_may_not_run_does_not_end_transaction()
    {
        const string sql = """
            BEGIN TRAN;
            WHILE 1 = 0
            BEGIN
                ROLLBACK;
            END;
            DELETE FROM [Orders];
            COMMIT;
            """;

        Findings(sql, "ESG006").ShouldHaveSingleItem().LineNumber.ShouldBe(6);
    }

    [Fact]
    public void Esg005_accepts_inline_unique_constraint_added_by_alter_table() =>
        Findings("ALTER TABLE [Orders] ADD [CustomerId] int NULL UNIQUE REFERENCES [Customers] ([Id]);", "ESG005")
            .ShouldBeEmpty();

    // ESG007 ---------------------------------------------------------------

    [Fact]
    public void Esg007_flags_ef_core_column_rename()
    {
        var finding = Findings("BEGIN TRANSACTION;\nEXEC sp_rename N'[Customers].[Name]', N'FullName', 'COLUMN';\nCOMMIT;", "ESG007")
            .ShouldHaveSingleItem();

        finding.Severity.ShouldBe(Severity.High);
        finding.LineNumber.ShouldBe(2);
        finding.Message.ShouldStartWith("Column '[Customers].[Name]' is renamed to 'FullName'");
    }

    [Theory]
    [InlineData("EXEC sp_rename N'[Customers]', N'Clients', 'OBJECT';")]
    [InlineData("EXEC sp_rename N'[Customers]', N'Clients';")]
    [InlineData("EXEC sys.sp_rename 'dbo.Customers', 'Clients';")]
    [InlineData("EXEC sp_rename @objname = N'[Customers].[Name]', @newname = N'FullName', @objtype = 'COLUMN';")]
    [InlineData("EXEC sp_rename @objtype = 'COLUMN', @newname = N'FullName', @objname = N'[Customers].[Name]';")]
    [InlineData("DECLARE @old nvarchar(200) = N'Customers'; EXEC sp_rename @old, N'Clients';")]
    [InlineData("IF NOT EXISTS (SELECT 1 FROM [__EFMigrationsHistory]) BEGIN EXEC sp_rename N'[Customers]', N'Clients'; END;")]
    [InlineData("EXEC(N'EXEC sp_rename N''[Customers]'', N''Clients'';');")]
    [InlineData("ALTER SCHEMA [sales] TRANSFER [dbo].[Customers];")]
    [InlineData("ALTER SCHEMA [sales] TRANSFER OBJECT::[dbo].[Customers];")]
    [InlineData("CREATE TABLE [sales].[T] ([Id] int NULL); EXEC sp_rename N'[dbo].[T]', N'U';")]
    public void Esg007_flags_other_renames(string sql) => Findings(sql, "ESG007").ShouldHaveSingleItem();

    [Theory]
    [InlineData("EXEC sp_rename N'[Customers].[IX_Old]', N'IX_New', 'INDEX';")]
    [InlineData("EXEC sp_rename N'[Customers].[IX_Old]', N'IX_New', N'index';")]
    [InlineData("EXEC sp_rename @objname = N'dbo.T.S', @newname = N'S2', @objtype = 'STATISTICS';")]
    [InlineData("CREATE TABLE [T] ([Id] int NULL); EXEC sp_rename N'[T]', N'U';")]
    [InlineData("CREATE TABLE [dbo].[T] ([Id] int NULL); EXEC sp_rename N'[dbo].[T].[Id]', N'Key', 'COLUMN';")]
    [InlineData("ALTER SCHEMA [sales] TRANSFER TYPE::[dbo].[Code];")]
    [InlineData("EXEC dbo.Rename N'Customers', N'Clients';")]
    public void Esg007_ignores_names_queries_do_not_use(string sql) => Findings(sql, "ESG007").ShouldBeEmpty();

    [Fact]
    public void Esg007_shortens_overlong_names() =>
        Findings($"EXEC sp_rename N'[T]', N'{new string('x', 100_000)}';", "ESG007").ShouldHaveSingleItem()
            .Message.Length.ShouldBeLessThan(600);

    // ESG008 ---------------------------------------------------------------

    [Fact]
    public void Esg008_flags_max_column_with_default()
    {
        var finding = Findings("ALTER TABLE [Orders] ADD [Notes] nvarchar(max) NOT NULL DEFAULT N'';", "ESG008").ShouldHaveSingleItem();

        finding.Severity.ShouldBe(Severity.Medium);
        finding.LineNumber.ShouldBe(1);
        finding.Message.ShouldContain("Orders.Notes");
    }

    [Theory]
    [InlineData("ALTER TABLE [Orders] ADD [X] varbinary(max) NOT NULL DEFAULT 0x;")]
    [InlineData("ALTER TABLE [Orders] ADD [X] xml NOT NULL DEFAULT N'';")]
    [InlineData("ALTER TABLE [Orders] ADD [X] uniqueidentifier NOT NULL DEFAULT (NEWID());")]
    [InlineData("ALTER TABLE [Orders] ADD [X] uniqueidentifier NOT NULL CONSTRAINT [DF] DEFAULT NEWSEQUENTIALID();")]
    [InlineData("ALTER TABLE [Orders] ADD [X] uniqueidentifier NOT NULL, CONSTRAINT [DF] DEFAULT NEWID() FOR [X];")]
    [InlineData("ALTER TABLE [Orders] ADD [X] uniqueidentifier NULL DEFAULT NEWID() WITH VALUES;")]
    [InlineData("ALTER TABLE [Orders] ADD [X] bit NULL DEFAULT 0 WITH VALUES;")]
    [InlineData("ALTER TABLE [Orders] ADD [X] uniqueidentifier DEFAULT NEWID() PRIMARY KEY;")]
    [InlineData("ALTER TABLE [Orders] ADD [X] uniqueidentifier DEFAULT NEWID(), CONSTRAINT [PK] PRIMARY KEY ([X]);")]
    [InlineData("ALTER TABLE [Orders] ADD [X] int NOT NULL DEFAULT NEXT VALUE FOR [dbo].[Numbers];")]
    [InlineData("ALTER TABLE [Orders] ADD [X] int NOT NULL DEFAULT dbo.NextCode();")]
    [InlineData("ALTER TABLE [Orders] ADD [RowVersion] rowversion NOT NULL;")]
    [InlineData("ALTER TABLE [Orders] ADD [RowVersion] rowversion NULL;")]
    [InlineData("ALTER TABLE [Orders] ADD [X] int NOT NULL IDENTITY;")]
    [InlineData("ALTER TABLE [Orders] ADD [X] AS ([Qty] * 2) PERSISTED;")]
    public void Esg008_flags_columns_written_to_every_row(string sql) => Findings(sql, "ESG008").ShouldHaveSingleItem();

    [Theory]
    [InlineData("ALTER TABLE [Orders] ADD [X] nvarchar(64) NOT NULL DEFAULT N'';")] // The edition is not known.
    [InlineData("ALTER TABLE [Orders] ADD [X] datetime2 NOT NULL DEFAULT (GETUTCDATE());")]
    [InlineData("ALTER TABLE [Orders] ADD [X] datetime2 NOT NULL DEFAULT DATEADD(day, 1, SYSUTCDATETIME());")]
    [InlineData("ALTER TABLE [Orders] ADD [X] nvarchar(max) NULL;")]
    [InlineData("ALTER TABLE [Orders] ADD [X] nvarchar(max) NULL DEFAULT N'';")]
    [InlineData("ALTER TABLE [Orders] ADD [X] nvarchar(max) NOT NULL;")] // ESG001: it fails instead.
    [InlineData("ALTER TABLE [Orders] ADD [X] AS ([Qty] * 2);")]
    [InlineData("ALTER TABLE #work ADD [X] uniqueidentifier NOT NULL DEFAULT NEWID();")]
    [InlineData("CREATE TABLE [T] ([Id] int NULL); ALTER TABLE [T] ADD [X] nvarchar(max) NOT NULL DEFAULT N'';")]
    public void Esg008_ignores_metadata_only_columns(string sql) => Findings(sql, "ESG008").ShouldBeEmpty();

    // Columns without NULL or NOT NULL --------------------------------------

    [Theory]
    [InlineData("SET ANSI_NULL_DFLT_OFF ON;")]
    [InlineData("SET ANSI_NULL_DFLT_ON OFF;")]
    [InlineData("SET ANSI_DEFAULTS OFF;")]
    [InlineData("SET ANSI_NULLS, ANSI_NULL_DFLT_OFF ON;")]
    public void A_session_setting_can_make_added_columns_not_null(string setting)
    {
        const string withDefault = "ALTER TABLE [Orders] ADD [X] nvarchar(max) DEFAULT N'';";
        const string withoutDefault = "ALTER TABLE [Orders] ADD [X] int;";

        Findings(withDefault, "ESG008").ShouldBeEmpty();
        Findings($"{setting}\n{withDefault}", "ESG008").ShouldHaveSingleItem();
        Findings($"{setting}\nEXEC(N'{withDefault.Replace("'", "''", StringComparison.Ordinal)}');", "ESG008").ShouldHaveSingleItem();
        Findings(withoutDefault, "ESG001").ShouldBeEmpty();
        Findings($"{setting}\n{withoutDefault}", "ESG001").ShouldHaveSingleItem();
        Findings($"{setting}\n{withoutDefault}", "ESG008").ShouldBeEmpty();
    }

    [Theory]
    [InlineData("SET ANSI_NULL_DFLT_ON ON; ALTER TABLE [Orders] ADD [X] int;")]
    [InlineData("SET ANSI_NULL_DFLT_OFF OFF; ALTER TABLE [Orders] ADD [X] int;")]
    [InlineData("SET ANSI_NULL_DFLT_OFF ON; ALTER TABLE [Orders] ADD [X] int NULL;")]
    [InlineData("ALTER TABLE [Orders] ADD [i] int NULL, [I] int IDENTITY, CONSTRAINT [PK] PRIMARY KEY ([I]);")]
    public void Other_settings_and_explicit_null_keep_added_columns_nullable(string sql) =>
        Findings(sql, "ESG001").ShouldBeEmpty();

    [Fact]
    public void Esg001_flags_a_primary_key_column_without_a_default() =>
        Findings("ALTER TABLE [Orders] ADD [Id] int CONSTRAINT [PK] PRIMARY KEY;", "ESG001").ShouldHaveSingleItem();
}
