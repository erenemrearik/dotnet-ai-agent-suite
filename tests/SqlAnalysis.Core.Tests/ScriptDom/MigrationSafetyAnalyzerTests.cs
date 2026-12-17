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
            .ShouldBe(["ESG001", "ESG002", "ESG003", "ESG004", "ESG005", "ESG006"]);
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
