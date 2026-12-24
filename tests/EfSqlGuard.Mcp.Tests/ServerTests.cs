using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Protocol;
using SqlAnalysis.Core.ExecutionPlan;
using SqlAnalysis.Core.Models;
using SqlAnalysis.Core.Schema;

namespace EfSqlGuard.Mcp.Tests;

public sealed class ServerTests
{
    private static string TestData(string name) =>
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "TestData", name));

    // Results are JSON text: no outputSchema keeps the tool list within the token budget.
    private static JsonElement Json(CallToolResult result) =>
        JsonElement.Parse(Text(result));

    private static string Text(CallToolResult result) =>
        string.Concat(result.Content.OfType<TextContentBlock>().Select(t => t.Text));

    [Fact]
    public async Task Lists_four_read_only_tools()
    {
        await using var server = await InMemoryServer.StartAsync();

        var tools = await server.Client.ListToolsAsync(cancellationToken: TestContext.Current.CancellationToken);

        tools.Select(t => t.Name).Order(StringComparer.Ordinal).ShouldBe(["analyze_ef_log", "analyze_ef_query", "audit_ef_migration", "inspect_schema_safe"]);
        foreach (var tool in tools)
        {
            var annotations = tool.ProtocolTool.Annotations.ShouldNotBeNull();
            annotations.ReadOnlyHint.ShouldBe(true);
            annotations.DestructiveHint.ShouldNotBe(true);
            annotations.OpenWorldHint.ShouldBe(false);
        }
    }

    [Fact]
    public async Task Schema_tool_advertises_the_table_count_limits_enforced_by_the_inspector()
    {
        await using var server = await InMemoryServer.StartAsync();
        var tools = await server.Client.ListToolsAsync(cancellationToken: TestContext.Current.CancellationToken);
        var schema = tools.Single(t => t.Name == "inspect_schema_safe").ProtocolTool.InputSchema;
        var names = schema.GetProperty("properties").GetProperty("tableNames");

        names.GetProperty("minItems").GetInt32().ShouldBe(1);
        names.GetProperty("maxItems").GetInt32().ShouldBe(SchemaInspectorOptions.Default.MaxTables);
    }

    [Fact]
    public async Task Tool_definitions_stay_within_the_token_budget()
    {
        await using var server = await InMemoryServer.StartAsync();

        var tools = await server.Client.ListToolsAsync(cancellationToken: TestContext.Current.CancellationToken);

        // ~4 characters per token. Budget: under 1,200 tokens for the whole server, about 180 per
        // tool. Output schemas alone cost ~250 tokens per tool here, so tools return JSON text.
        var serialized = JsonSerializer.Serialize(tools.Select(t => t.ProtocolTool), EfSqlGuardServer.JsonOptions);
        TestContext.Current.SendDiagnosticMessage($"tools/list payload: {serialized.Length} characters");
        serialized.Length.ShouldBeLessThan(4_800);
        foreach (var tool in tools)
        {
            tool.ProtocolTool.OutputSchema.ShouldBeNull();
            JsonSerializer.Serialize(tool.ProtocolTool, EfSqlGuardServer.JsonOptions).Length
                .ShouldBeLessThan(720, $"{tool.Name} definition is over ~180 tokens");
        }
    }

    [Fact]
    public async Task Audit_runs_every_rule_and_returns_severities_as_names()
    {
        await using var server = await InMemoryServer.StartAsync();

        var result = await server.CallAsync("audit_ef_migration", "migrationSql", TestData("ef-unsafe-release.sql"));

        result.IsError.ShouldNotBe(true);
        var audit = Json(result);
        audit.GetProperty("isSafeForZeroDowntime").GetBoolean().ShouldBeFalse();
        var findings = audit.GetProperty("findings").EnumerateArray().ToList();
        findings.Select(f => f.GetProperty("ruleId").GetString()).Distinct().Count().ShouldBe(8);
        findings.ShouldContain(f => f.GetProperty("severity").GetString() == "Critical");
    }

    [Fact]
    public async Task Empty_input_is_a_tool_error_the_agent_can_read()
    {
        await using var server = await InMemoryServer.StartAsync();

        var result = await server.CallAsync("audit_ef_migration", "migrationSql", "  ");

        result.IsError.ShouldBe(true);
        Text(result).ShouldContain("migrationSql is empty");
    }

    [Fact]
    public async Task Oversized_input_is_refused()
    {
        await using var server = await InMemoryServer.StartAsync(new EfSqlGuardOptions { MaxSqlCharacters = 10 });

        var result = await server.CallAsync("audit_ef_migration", "migrationSql", "SELECT 1234567890;");

        result.IsError.ShouldBe(true);
        Text(result).ShouldContain("limit");
    }

    [Fact]
    public async Task Query_analysis_without_a_connection_explains_how_to_configure_one()
    {
        await using var server = await InMemoryServer.StartAsync();

        var result = await server.CallAsync("analyze_ef_query", "sql", "SELECT 1;");

        result.IsError.ShouldBe(true);
        Text(result).ShouldContain(EfSqlGuardOptions.ConnectionVariable);
    }

    [Fact]
    public async Task Refused_sql_reports_why_without_contacting_the_server()
    {
        // Points nowhere: validation must answer before any connection attempt.
        var options = new EfSqlGuardOptions { ConnectionString = "Server=tcp:127.0.0.1,1;Connect Timeout=1;Integrated Security=true" };
        await using var server = await InMemoryServer.StartAsync(options);

        var result = await server.CallAsync("analyze_ef_query", "sql", "DELETE FROM dbo.Orders;");

        result.IsError.ShouldBe(true);
        Text(result).ShouldContain("Only SELECT and DECLARE");
    }

    [Fact]
    public async Task Connection_failures_do_not_reveal_the_connection_string()
    {
        var options = new EfSqlGuardOptions
        {
            ConnectionString = "Server=tcp:127.0.0.1,1;Database=SecretShop;User Id=secret_login;Password=hunter2;Connect Timeout=1",
        };
        await using var server = await InMemoryServer.StartAsync(options);

        var result = await server.CallAsync("analyze_ef_query", "sql", "SELECT 1 AS One;");

        result.IsError.ShouldBe(true);
        var text = Text(result);
        text.ShouldContain("Could not connect");
        text.ShouldNotContain("127.0.0.1");
        text.ShouldNotContain("SecretShop");
        text.ShouldNotContain("secret_login");
        text.ShouldNotContain("hunter2");
    }

    [Fact]
    public async Task An_invalid_connection_string_is_reported_without_quoting_it()
    {
        var options = new EfSqlGuardOptions { ConnectionString = "Server=x;Pasword=hunter2" };
        await using var server = await InMemoryServer.StartAsync(options);

        var result = await server.CallAsync("analyze_ef_query", "sql", "SELECT 1 AS One;");

        result.IsError.ShouldBe(true);
        Text(result).ShouldContain("is not a valid SQL Server connection string");
        Text(result).ShouldNotContain("hunter2");
    }

    [Fact]
    public async Task Query_analysis_returns_the_plan_summary()
    {
        var plan = TestData("missing-index.sqlplan");
        await using var server = await InMemoryServer.StartAsync(overrides: services =>
            services.AddSingleton<IShowPlanXmlFetcher>(new FixedPlanFetcher(plan)));

        var result = await server.CallAsync("analyze_ef_query", "sql", "SELECT Id FROM dbo.Orders WHERE Status = 'open';");

        result.IsError.ShouldNotBe(true);
        var summary = Json(result);
        summary.GetProperty("severity").GetString().ShouldBe("High");
        summary.GetProperty("missingIndexes")[0].GetProperty("table").GetString().ShouldBe("[dbo].[Orders]");
        summary.GetProperty("findings")[0].GetProperty("kind").GetString().ShouldBe("IndexScan");
    }

    [Fact]
    public async Task Schema_inspection_without_a_connection_explains_how_to_configure_one()
    {
        await using var server = await InMemoryServer.StartAsync();

        var result = await server.CallAsync("inspect_schema_safe", "tableNames", new List<string> { "dbo.Orders" });

        result.IsError.ShouldBe(true);
        Text(result).ShouldContain(EfSqlGuardOptions.ConnectionVariable);
    }

    [Fact]
    public async Task Schema_inspection_refuses_other_databases_before_connecting()
    {
        var options = new EfSqlGuardOptions { ConnectionString = "Server=tcp:127.0.0.1,1;Connect Timeout=1;Integrated Security=true" };
        await using var server = await InMemoryServer.StartAsync(options);

        var result = await server.CallAsync("inspect_schema_safe", "tableNames", new List<string> { "otherdb.dbo.Orders" });

        result.IsError.ShouldBe(true);
        Text(result).ShouldContain("another database");
    }

    [Fact]
    public async Task Schema_inspection_returns_the_summary()
    {
        var summary = new SchemaSummary(
            [new TableSummary("[dbo].[Orders]", 42, IsHeap: false, Indexes: [], ForeignKeys: [])],
            NotFound: ["dbo.Nope"],
            Truncated: false);
        await using var server = await InMemoryServer.StartAsync(overrides: services =>
            services.AddSingleton<ISchemaInspector>(new FixedSchemaInspector(summary)));

        var result = await server.CallAsync("inspect_schema_safe", "tableNames", new List<string> { "dbo.Orders", "dbo.Nope" });

        result.IsError.ShouldNotBe(true);
        var json = Json(result);
        json.GetProperty("tables")[0].GetProperty("approximateRowCount").GetInt64().ShouldBe(42);
        json.GetProperty("notFound")[0].GetString().ShouldBe("dbo.Nope");
    }

    private sealed class FixedPlanFetcher(string plan) : IShowPlanXmlFetcher
    {
        public Task<string> FetchAsync(string sql, CancellationToken cancellationToken = default) => Task.FromResult(plan);
    }

    private sealed class FixedSchemaInspector(SchemaSummary summary) : ISchemaInspector
    {
        public Task<SchemaSummary> InspectAsync(IReadOnlyList<string> tableNames, CancellationToken cancellationToken = default) =>
            Task.FromResult(summary);
    }
}
