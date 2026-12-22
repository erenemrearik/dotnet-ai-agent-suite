using SqlAnalysis.Core.Models;
using SqlAnalysis.Core.ScriptDom;

namespace SqlAnalysis.Core.Tests.ScriptDom;

public sealed class MigrationSafetyAnalyzerTests
{
    private static readonly MigrationSafetyAnalyzer Analyzer = new();

    private static string TestScript(string name) =>
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "TestData", "Migrations", name));

    [Fact]
    public void Safe_ef_core_script_has_no_findings()
    {
        var result = Analyzer.Audit(TestScript("ef-add-table-safe.sql"));

        result.Findings.ShouldBeEmpty();
        result.IsSafeForZeroDowntime.ShouldBeTrue();
        result.Truncated.ShouldBeFalse();
    }

    [Fact]
    public void Unsafe_ef_core_script_reports_every_rule_in_line_order()
    {
        var result = Analyzer.Audit(TestScript("ef-unsafe-release.sql"));

        result.IsSafeForZeroDowntime.ShouldBeFalse();
        result.Findings.Select(f => f.RuleId).Distinct().Order(StringComparer.Ordinal)
            .ShouldBe(["ESG001", "ESG002", "ESG003", "ESG004", "ESG005", "ESG006", "ESG007", "ESG008"]);
        result.Findings.Select(f => f.LineNumber).ShouldBeInOrder(SortDirection.Ascending);
    }

    [Fact]
    public void Parse_errors_are_reported_and_make_the_script_unsafe()
    {
        var result = Analyzer.Audit("ALTER TABLE [Orders] ADD COLUMN;");

        result.IsSafeForZeroDowntime.ShouldBeFalse();
        result.Findings.ShouldNotBeEmpty();
        result.Findings.ShouldAllBe(f => f.RuleId == MigrationSafetyAnalyzer.ParseErrorRuleId);
    }

    [Fact]
    public void Findings_are_capped_and_marked_truncated()
    {
        var sql = string.Join('\n', Enumerable.Range(1, 10).Select(i => $"ALTER TABLE [T{i}] DROP COLUMN [C];"));

        var result = Analyzer.Audit(sql, new MigrationAuditOptions { MaxFindings = 3 });

        result.Findings.Count.ShouldBe(3);
        result.Truncated.ShouldBeTrue();
        result.Findings.Select(f => f.LineNumber).ShouldBe([1, 2, 3]);
    }

    [Theory]
    [InlineData("EXEC(N'DROP TABLE [dbo].[Orders];');")]
    [InlineData("EXECUTE (N'DROP TABLE ' + N'[dbo].[Orders];');")]
    [InlineData("EXEC sp_executesql N'DROP TABLE [dbo].[Orders];';")]
    public void Constant_dynamic_sql_is_analysed(string sql)
    {
        var result = Analyzer.Audit(sql);

        result.IsSafeForZeroDowntime.ShouldBeFalse();
        result.Findings.ShouldHaveSingleItem().RuleId.ShouldBe("ESG002");
    }

    [Fact]
    public void Dynamic_sql_findings_point_at_the_exec_line()
    {
        const string sql = """
            BEGIN TRANSACTION;
            EXEC(N'UPDATE [Orders] SET [Status] = 2;');
            COMMIT;
            """;

        var finding = Analyzer.Audit(sql).Findings.ShouldHaveSingleItem();
        finding.RuleId.ShouldBe("ESG006");
        finding.LineNumber.ShouldBe(2);
    }

    [Fact]
    public void Dynamic_sql_on_the_branch_that_keeps_the_transaction_open_is_transactional()
    {
        const string sql = """
            BEGIN TRAN;
            IF 1 = 0
                ROLLBACK;
            ELSE
                EXEC(N'DELETE FROM [Orders];');
            COMMIT;
            """;

        var finding = Analyzer.Audit(sql).Findings.ShouldHaveSingleItem();
        finding.RuleId.ShouldBe("ESG006");
        finding.LineNumber.ShouldBe(5);
    }

    [Fact]
    public void Dynamic_sql_built_from_variables_is_reported_as_unanalysable()
    {
        const string sql = """
            DECLARE @sql nvarchar(max) = N'DROP TABLE [dbo].[Orders];';
            EXEC(@sql);
            """;

        var result = Analyzer.Audit(sql);

        result.IsSafeForZeroDowntime.ShouldBeFalse();
        var finding = result.Findings.ShouldHaveSingleItem();
        finding.RuleId.ShouldBe(MigrationSafetyAnalyzer.ParseErrorRuleId);
        finding.LineNumber.ShouldBe(2);
    }

    [Fact]
    public void Ef_core_dropping_a_default_constraint_by_variable_is_not_reported()
    {
        // What EF Core 10 emits before AlterColumn; here the ALTER COLUMN only widens the column.
        const string sql = """
            DECLARE @var nvarchar(max);
            SELECT @var = QUOTENAME([d].[name])
            FROM [sys].[default_constraints] [d]
            INNER JOIN [sys].[columns] [c] ON [d].[parent_column_id] = [c].[column_id] AND [d].[parent_object_id] = [c].[object_id]
            WHERE ([d].[parent_object_id] = OBJECT_ID(N'[Customers]') AND [c].[name] = N'FullName');
            IF @var IS NOT NULL EXEC(N'ALTER TABLE [Customers] DROP CONSTRAINT ' + @var + ';');
            ALTER TABLE [Customers] ALTER COLUMN [FullName] nvarchar(400) NOT NULL;
            """;

        var result = Analyzer.Audit(sql);

        result.Findings.ShouldAllBe(f => f.RuleId != MigrationSafetyAnalyzer.ParseErrorRuleId);
    }

    [Theory]
    [InlineData("EXEC(N'ALTER TABLE [Customers] DROP COLUMN ' + @var + ';');")]
    [InlineData("EXEC(N'ALTER TABLE ' + @var + N' DROP CONSTRAINT [DF_Customers_Name];');")]
    [InlineData("EXEC(N'ALTER TABLE [Customers] DROP CONSTRAINT ' + @var + N'; DROP TABLE [Customers];');")]
    [InlineData("EXEC(N'ALTER TABLE [Customers] DROP ' + @var + ';');")]
    [InlineData("EXEC(N'DROP TABLE ' + @var);")]
    [InlineData("EXEC(N'ALTER TABLE [Customers] DROP CONSTRAINT [DF_X] -- ' + @var + ';');")]
    [InlineData("EXEC(N'ALTER TABLE [Customers] DROP CONSTRAINT ' + @var + N' ');")]
    [InlineData("EXEC('ALTER TABLE [Customers] DROP CONSTRAINT ' + @var + ';');")]
    public void Other_dynamic_sql_built_from_a_variable_stays_unanalysable(string exec)
    {
        var result = Analyzer.Audit($"DECLARE @var nvarchar(max);\nSELECT @var = QUOTENAME(N'X');\n{exec}");

        result.Findings.ShouldContain(f => f.RuleId == MigrationSafetyAnalyzer.ParseErrorRuleId && f.LineNumber == 3);
    }

    [Theory]
    [InlineData("DECLARE @var nvarchar(max) = N'[DF_X]; DROP TABLE [Customers]';")]
    [InlineData("DECLARE @var nvarchar(max);\nSET @var = N'[DF_X]; DROP TABLE [Customers]';")]
    [InlineData("DECLARE @var nvarchar(max);\nSELECT @var = QUOTENAME(N'DF_X') + N'; DROP TABLE [Customers]';")]
    [InlineData("DECLARE @var nvarchar(max);\nSELECT @var = QUOTENAME(N'DF_X');\nSET @var += N'; DROP TABLE [Customers]';")]
    [InlineData("DECLARE @var nvarchar(max);\nSELECT @var = QUOTENAME(N'DF_X');\nEXEC [dbo].[GetName] @var OUTPUT;")]
    [InlineData("DECLARE @var nvarchar(max);\nSELECT @var = QUOTENAME(N'DF_X');\nUPDATE [T] SET @var = [Name];")]
    [InlineData("DECLARE @var nvarchar(max);")]
    [InlineData("DECLARE @var nvarchar(max);\nSELECT @var = QUOTENAME(N'DF_X');\nGO\nDECLARE @var nvarchar(max) = N'[DF_X]; DROP TABLE [Customers]';")]
    [InlineData("DECLARE @other nvarchar(max);\nSELECT @var = QUOTENAME(N'DF_X');")]
    [InlineData("DECLARE @var varchar(max);\nSELECT @var = QUOTENAME(N'DF_X');")]
    [InlineData("DECLARE @var nvarchar(10);\nSELECT @var = QUOTENAME(N'DF_X');")]
    [InlineData("DECLARE @VAR nvarchar(max);\nSELECT @VAR = QUOTENAME(N'DF_X');")]
    [InlineData("DECLARE @var nvarchar(max);\nSELECT @var = QUOTENAME(N'DF_X');\nSET @v\u00e1r = N'[DF_X]; DROP TABLE [Customers]';")]
    public void A_constraint_name_variable_must_only_ever_hold_quotename(string assignments)
    {
        var result = Analyzer.Audit($"{assignments}\nEXEC(N'ALTER TABLE [Orders] DROP CONSTRAINT ' + @var + ';');");

        result.IsSafeForZeroDowntime.ShouldBeFalse();
        result.Findings.ShouldContain(f => f.RuleId == MigrationSafetyAnalyzer.ParseErrorRuleId);
    }

    [Fact]
    public void A_parameter_of_dynamic_sql_is_not_a_quoted_name_even_if_set_later()
    {
        // Inside the payload @var comes from the caller; the QUOTENAME runs only after the EXEC.
        const string sql = """
            EXEC sp_executesql N'EXEC(N''ALTER TABLE [Orders] DROP CONSTRAINT '' + @var + '';'');
            SET @var = QUOTENAME(N''DF_X'');', N'@var nvarchar(max)', @var = N'[DF_X]; DROP TABLE [Customers]';
            """;

        Analyzer.Audit(sql).Findings.ShouldContain(f => f.RuleId == MigrationSafetyAnalyzer.ParseErrorRuleId);
    }

    [Fact]
    public void A_same_named_variable_in_another_batch_does_not_matter()
    {
        const string sql = """
            DECLARE @var int = 1;
            GO
            DECLARE @var nvarchar(max);
            SELECT @var = QUOTENAME(N'DF_Customers_FullName');
            IF @var IS NOT NULL EXEC(N'ALTER TABLE [Customers] DROP CONSTRAINT ' + @var + ';');
            """;

        Analyzer.Audit(sql).Findings.ShouldBeEmpty();
    }

    [Fact]
    public void Calling_a_stored_procedure_is_not_dynamic_sql() =>
        Analyzer.Audit("EXEC [dbo].[RebuildStatistics];").Findings.ShouldBeEmpty();

    [Fact]
    public void Empty_script_is_safe() =>
        Analyzer.Audit(string.Empty).IsSafeForZeroDowntime.ShouldBeTrue();

    [Fact]
    public void Low_severity_findings_do_not_make_the_script_unsafe()
    {
        var analyzer = new MigrationSafetyAnalyzer([new AlwaysLowRule()]);

        var result = analyzer.Audit("SELECT 1;");

        result.Findings.ShouldHaveSingleItem();
        result.IsSafeForZeroDowntime.ShouldBeTrue();
    }

    [Fact]
    public void Rejects_non_positive_max_findings() =>
        Should.Throw<ArgumentOutOfRangeException>(() => Analyzer.Audit("SELECT 1;", new MigrationAuditOptions { MaxFindings = 0 }));

    [Fact]
    public void Default_rules_have_unique_ids()
    {
        var ids = MigrationSafetyAnalyzer.DefaultRules.Select(r => r.RuleId).ToList();

        ids.ShouldBeUnique();
        ids.ShouldNotContain(MigrationSafetyAnalyzer.ParseErrorRuleId);
    }

    private sealed class AlwaysLowRule : IMigrationRule
    {
        public string RuleId => "TEST001";

        public string Title => "Always low";

        public IEnumerable<MigrationFinding> Evaluate(MigrationScript script) =>
            [new MigrationFinding(RuleId, Severity.Low, 1, "low", "none")];
    }
}
