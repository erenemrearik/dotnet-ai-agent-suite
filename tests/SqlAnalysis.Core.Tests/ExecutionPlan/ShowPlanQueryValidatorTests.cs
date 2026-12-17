using SqlAnalysis.Core.ExecutionPlan;

namespace SqlAnalysis.Core.Tests.ExecutionPlan;

public sealed class ShowPlanQueryValidatorTests
{
    [Theory]
    [InlineData("SELECT Id FROM dbo.Orders WHERE Id = 1;")]
    [InlineData("WITH o AS (SELECT Id FROM dbo.Orders) SELECT COUNT(*) FROM o;")]
    [InlineData("DECLARE @__customerId_0 int = 7;\nSELECT [o].[Id] FROM [Orders] AS [o] WHERE [o].[CustomerId] = @__customerId_0;")]
    [InlineData("SELECT 1; SELECT 2;")]
    public void Select_and_declare_batches_are_accepted(string sql) =>
        ShowPlanQueryValidator.FindProblem(sql).ShouldBeNull();

    [Theory]
    [InlineData("INSERT INTO dbo.Orders (Id) VALUES (1);", "Insert")]
    [InlineData("UPDATE dbo.Orders SET Total = 0;", "Update")]
    [InlineData("DELETE FROM dbo.Orders;", "Delete")]
    [InlineData("MERGE dbo.Orders AS t USING dbo.Orders AS s ON t.Id = s.Id WHEN MATCHED THEN DELETE;", "Merge")]
    [InlineData("DROP TABLE dbo.Orders;", "DropTable")]
    [InlineData("SET SHOWPLAN_XML OFF;", "line 1")]
    [InlineData("SELECT 1; SET SHOWPLAN_XML OFF; DELETE FROM dbo.Orders;", "line 1")]
    [InlineData("TRUNCATE TABLE dbo.Orders;", "TruncateTable")]
    public void Statements_other_than_select_and_declare_are_rejected(string sql, string expected) =>
        ShowPlanQueryValidator.FindProblem(sql).ShouldNotBeNull().ShouldContain(expected);

    [Fact]
    public void Exec_is_rejected_with_a_hint_to_use_declare_form()
    {
        var problem = ShowPlanQueryValidator.FindProblem(
            "EXEC sp_executesql N'SELECT 1 WHERE @p = 1', N'@p int', @p = 1;");

        problem.ShouldNotBeNull().ShouldContain("ToQueryString()");
    }

    [Fact]
    public void Select_into_is_rejected() =>
        ShowPlanQueryValidator.FindProblem("SELECT Id INTO dbo.Copy FROM dbo.Orders;")
            .ShouldNotBeNull().ShouldContain("INTO");

    [Theory]
    [InlineData("SELECT 1;\nGO\nSELECT 2;")]
    [InlineData("SELECT 1;\nGO")]
    [InlineData("SELECT 1;\nGO\n")]
    public void Batch_separators_are_rejected(string sql) =>
        ShowPlanQueryValidator.FindProblem(sql).ShouldNotBeNull().ShouldContain("GO");

    [Fact]
    public void Declare_without_select_is_rejected() =>
        ShowPlanQueryValidator.FindProblem("DECLARE @x int = 1;")
            .ShouldNotBeNull().ShouldContain("no SELECT");

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void Empty_query_is_rejected(string sql) =>
        ShowPlanQueryValidator.FindProblem(sql).ShouldNotBeNull();

    [Fact]
    public void Parse_errors_are_rejected_with_the_line() =>
        ShowPlanQueryValidator.FindProblem("SELECT FROM WHERE;")
            .ShouldNotBeNull().ShouldContain("could not be parsed (line 1)");

    [Theory]
    [InlineData("SELECT * FROM LinkedSrv.Sales.dbo.Orders;", "Linked-server")]
    [InlineData("SELECT * FROM OPENROWSET('SQLNCLI', 'Server=x;', 'SELECT 1') AS r;", "OPENROWSET")]
    [InlineData("SELECT * FROM OPENROWSET(BULK 'C:\\data.csv', SINGLE_CLOB) AS r;", "OPENROWSET")]
    [InlineData("SELECT * FROM OPENQUERY(LinkedSrv, 'SELECT 1');", "OPENQUERY")]
    [InlineData("SELECT * FROM OPENDATASOURCE('SQLNCLI', 'Data Source=x;').Sales.dbo.Orders;", "OPENDATASOURCE")]
    [InlineData("SELECT o.Id FROM dbo.Orders o WHERE EXISTS (SELECT 1 FROM LinkedSrv.Sales.dbo.Orders r WHERE r.Id = o.Id);", "Linked-server")]
    public void Queries_that_reach_other_servers_are_rejected(string sql, string expected) =>
        ShowPlanQueryValidator.FindProblem(sql).ShouldNotBeNull().ShouldContain(expected);
}
