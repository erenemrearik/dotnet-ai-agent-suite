using SqlAnalysis.Core.ExecutionPlan;
using SqlAnalysis.Core.Models;

namespace SqlAnalysis.Core.Tests.ExecutionPlan;

/// <summary>
/// Fixtures are real estimated plans captured from SQL Server 2025 LocalDB on a synthetic
/// database (Orders 200,000 rows, Customers 20,000, heap EventLog 100,000).
/// </summary>
public sealed class ShowPlanSummarizerTests
{
    private static readonly ShowPlanSummarizer Summarizer = new();

    private static PlanSummary Summarize(string fixture, ShowPlanSummaryOptions? options = null) =>
        Summarizer.Summarize(
            File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "TestData", "Plans", fixture + ".sqlplan")),
            options);

    [Fact]
    public void Clustered_index_seek_has_no_findings()
    {
        var summary = Summarize("clean-seek");

        summary.Findings.ShouldBeEmpty();
        summary.MissingIndexes.ShouldBeEmpty();
        summary.Severity.ShouldBe(Severity.Low);
        summary.EstimatedSubtreeCost.ShouldBe(0.0032831, tolerance: 1e-9);
        summary.Truncated.ShouldBeFalse();
    }

    [Fact]
    public void Filtered_heap_scan_on_a_large_table_is_high()
    {
        var finding = Summarize("heap-table-scan").Findings.ShouldHaveSingleItem();

        finding.Kind.ShouldBe(PlanFindingKind.TableScan);
        finding.Severity.ShouldBe(Severity.High);
        finding.Message.ShouldContain("[dbo].[EventLog]");
        finding.Message.ShouldContain("~100,000 rows to return ~2,000");
    }

    [Fact]
    public void Unfiltered_scans_for_count_are_not_reported()
    {
        var summary = Summarize("two-selects");

        summary.Findings.ShouldBeEmpty();
        summary.EstimatedSubtreeCost.ShouldBe(0.599579 + 0.100245, tolerance: 1e-9);
    }

    [Fact]
    public void Key_lookup_names_the_fetched_columns_and_counts_executions()
    {
        var finding = Summarize("key-lookup").Findings.ShouldHaveSingleItem();

        finding.Kind.ShouldBe(PlanFindingKind.KeyLookup);
        finding.Severity.ShouldBe(Severity.Low);
        finding.Message.ShouldContain("[dbo].[Orders]");
        finding.Message.ShouldContain("~10 times");
        finding.Message.ShouldContain("Status, Total");
    }

    [Fact]
    public void Statements_without_a_plan_are_skipped_and_ids_are_kept()
    {
        var summary = Summarize("ef-declare");

        summary.Findings.ShouldHaveSingleItem().StatementId.ShouldBe(2);
    }

    [Fact]
    public void Missing_index_lists_equality_then_inequality_keys_and_includes()
    {
        var summary = Summarize("missing-index");

        var index = summary.MissingIndexes.ShouldHaveSingleItem();
        index.Table.ShouldBe("[dbo].[Orders]");
        index.ImpactPercent.ShouldBe(67.9);
        index.KeyColumns.ShouldBe(["[Status]", "[CreatedAt]"]);
        index.IncludedColumns.ShouldBe(["[Total]"]);

        var scan = summary.Findings.ShouldHaveSingleItem();
        scan.Kind.ShouldBe(PlanFindingKind.IndexScan);
        scan.Message.ShouldContain("Clustered Index Scan on [dbo].[Orders] index [PK__Orders__3214EC07BB962491]");
        summary.Severity.ShouldBe(Severity.High);
    }

    [Fact]
    public void Implicit_conversion_that_blocks_a_seek_is_high_and_drops_the_database_name()
    {
        var summary = Summarize("implicit-convert");

        var convert = summary.Findings.Single(f => f.Kind == PlanFindingKind.ImplicitConversion);
        convert.Severity.ShouldBe(Severity.High);
        convert.Message.ShouldContain("CONVERT_IMPLICIT(nvarchar(100),[dbo].[Customers].[Email],0)=[@1]");
        convert.Message.ShouldNotContain("EsgPlanLab");

        var scan = summary.Findings.Single(f => f.Kind == PlanFindingKind.IndexScan);
        scan.Severity.ShouldBe(Severity.Medium);
        summary.Findings[0].ShouldBe(convert); // most severe first
    }

    [Fact]
    public void Join_without_predicate_is_high()
    {
        var summary = Summarize("no-join-predicate");

        summary.Findings.Single(f => f.Kind == PlanFindingKind.NoJoinPredicate).Severity.ShouldBe(Severity.High);
        summary.Severity.ShouldBe(Severity.High);
    }

    [Fact]
    public void Sp_executesql_batch_has_no_plan_to_summarise()
    {
        var summary = Summarize("ef-sp-executesql");

        summary.Findings.ShouldBeEmpty();
        summary.EstimatedSubtreeCost.ShouldBe(0);
    }

    [Fact]
    public void Findings_over_the_cap_are_dropped_keeping_the_most_severe()
    {
        var summary = Summarize("implicit-convert", new ShowPlanSummaryOptions { MaxFindings = 1 });

        summary.Truncated.ShouldBeTrue();
        summary.Findings.ShouldHaveSingleItem().Kind.ShouldBe(PlanFindingKind.ImplicitConversion);
    }

    [Fact]
    public void Missing_indexes_over_the_cap_set_truncated()
    {
        var summary = Summarize("missing-index", new ShowPlanSummaryOptions { MaxMissingIndexes = 0 });

        summary.MissingIndexes.ShouldBeEmpty();
        summary.Truncated.ShouldBeTrue();
    }

    /// <summary>A one-statement plan around <paramref name="queryPlanBody"/>, for shapes no fixture has.</summary>
    private static string SyntheticPlan(string queryPlanBody) => $"""
        <ShowPlanXML xmlns="{ShowPlanSummarizer.ShowPlanNamespace}"><BatchSequence><Batch><Statements>
        <StmtSimple StatementId="1" StatementSubTreeCost="1"><QueryPlan>{queryPlanBody}</QueryPlan></StmtSimple>
        </Statements></Batch></BatchSequence></ShowPlanXML>
        """;

    private static string Columns(string element, int count) =>
        string.Concat(Enumerable.Range(1, count).Select(i => $"""<{element} Schema="[dbo]" Table="[Wide]" Column="C{i}" Name="[C{i}]"/>"""));

    [Fact]
    public void Lookup_count_is_the_number_of_executions_even_when_a_residual_predicate_drops_rows()
    {
        // 5,000 lookups, but the residual predicate keeps only 1% of the rows they find.
        var plan = SyntheticPlan("""
            <RelOp PhysicalOp="Clustered Index Seek" EstimateRows="0.01" EstimateRebinds="4999" EstimateRewinds="0">
              <OutputList><ColumnReference Schema="[dbo]" Table="[Orders]" Column="Total"/></OutputList>
              <IndexScan Lookup="1"><Object Schema="[dbo]" Table="[Orders]" Index="[PK]" IndexKind="Clustered"/><Predicate/></IndexScan>
            </RelOp>
            """);

        var finding = Summarizer.Summarize(plan).Findings.ShouldHaveSingleItem();

        finding.Kind.ShouldBe(PlanFindingKind.KeyLookup);
        finding.Message.ShouldContain("~5,000 times");
        finding.Severity.ShouldBe(Severity.Medium);
    }

    [Fact]
    public void Lookup_advice_includes_columns_read_only_by_the_residual_predicate()
    {
        var plan = SyntheticPlan("""
            <RelOp PhysicalOp="Clustered Index Seek" EstimateRows="1" EstimateRebinds="9" EstimateRewinds="0">
              <OutputList><ColumnReference Schema="[dbo]" Table="[Orders]" Column="Total"/></OutputList>
              <IndexScan Lookup="1"><Object Schema="[dbo]" Table="[Orders]" IndexKind="Clustered"/>
                <Predicate><ScalarOperator><ColumnReference Schema="[dbo]" Table="[Orders]" Column="Status"/></ScalarOperator></Predicate>
              </IndexScan>
            </RelOp>
            """);

        Summarizer.Summarize(plan).Findings.ShouldHaveSingleItem().Message.ShouldContain("fetch Total, Status;");
    }

    [Fact]
    public void Lookup_advice_leaves_out_parameters_and_expressions()
    {
        // The shape SQL Server 2025 gives for WHERE [Status] = @status after a TOP ... ORDER BY seek.
        var plan = SyntheticPlan("""
            <RelOp PhysicalOp="Clustered Index Seek" EstimateRows="1" EstimateRebinds="400" EstimateRewinds="0">
              <OutputList><ColumnReference Schema="[dbo]" Table="[Orders]" Column="Total"/><ColumnReference Column="Expr1002"/></OutputList>
              <IndexScan Lookup="1"><Object Schema="[dbo]" Table="[Orders]" IndexKind="Clustered"/>
                <Predicate><ScalarOperator>
                  <ColumnReference Schema="[dbo]" Table="[Orders]" Column="Status"/><ColumnReference Column="@status"/>
                </ScalarOperator></Predicate>
              </IndexScan>
            </RelOp>
            """);

        Summarizer.Summarize(plan).Findings.ShouldHaveSingleItem().Message.ShouldContain("fetch Total, Status;");
    }

    [Fact]
    public void Long_column_lists_are_capped_and_mark_the_summary_truncated()
    {
        var plan = SyntheticPlan($"""
            <MissingIndexes><MissingIndexGroup Impact="90"><MissingIndex Schema="[dbo]" Table="[Wide]">
              <ColumnGroup Usage="EQUALITY">{Columns("Column", 1)}</ColumnGroup>
              <ColumnGroup Usage="INCLUDE">{Columns("Column", 15)}</ColumnGroup>
            </MissingIndex></MissingIndexGroup></MissingIndexes>
            <RelOp PhysicalOp="Clustered Index Seek" EstimateRows="1" EstimateRebinds="0" EstimateRewinds="0">
              <OutputList>{Columns("ColumnReference", 12)}</OutputList>
              <IndexScan Lookup="1"><Object Schema="[dbo]" Table="[Wide]" IndexKind="Clustered"/></IndexScan>
            </RelOp>
            """);

        var summary = Summarizer.Summarize(plan);

        summary.Truncated.ShouldBeTrue();
        summary.MissingIndexes.ShouldHaveSingleItem().IncludedColumns.Count.ShouldBe(10);
        summary.Findings.ShouldHaveSingleItem().Message.ShouldContain("C10 and 2 more");
    }

    [Theory]
    [InlineData("not xml")]
    [InlineData("<root/>")]
    [InlineData("<ShowPlanXML/>")]
    public void Input_that_is_not_showplan_xml_is_rejected(string xml) =>
        Should.Throw<ArgumentException>(() => Summarizer.Summarize(xml));

    [Fact]
    public void Dtd_is_refused()
    {
        const string xml = """
            <?xml version="1.0"?>
            <!DOCTYPE x [<!ENTITY e "boom">]>
            <ShowPlanXML xmlns="http://schemas.microsoft.com/sqlserver/2004/07/showplan">&e;</ShowPlanXML>
            """;

        Should.Throw<ArgumentException>(() => Summarizer.Summarize(xml));
    }

    [Fact]
    public void Plans_over_the_size_limit_are_rejected_before_parsing()
    {
        var options = new ShowPlanSummaryOptions { MaxPlanCharacters = 100 };

        Should.Throw<ArgumentException>(() => Summarize("clean-seek", options))
            .Message.ShouldContain("limit");
    }
}
