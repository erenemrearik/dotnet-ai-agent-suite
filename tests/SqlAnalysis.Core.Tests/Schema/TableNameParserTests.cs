using SqlAnalysis.Core.Schema;

namespace SqlAnalysis.Core.Tests.Schema;

public sealed class TableNameParserTests
{
    [Theory]
    [InlineData("Orders", null, "Orders")]
    [InlineData(" dbo.Orders ", "dbo", "Orders")]
    [InlineData("[sales].[Order Lines]", "sales", "Order Lines")]
    [InlineData("\"sales\".\"Orders\"", "sales", "Orders")]
    public void Parses_one_and_two_part_names(string input, string? schema, string table)
    {
        var parsed = TableNameParser.Parse([input], maxTables: 5).ShouldHaveSingleItem();

        parsed.Schema.ShouldBe(schema);
        parsed.Table.ShouldBe(table);
    }

    [Theory]
    [InlineData("otherdb.dbo.Orders", "another database")]
    [InlineData("srv.otherdb.dbo.Orders", "another database")]
    [InlineData("dbo.Orders; DROP TABLE dbo.Orders", "is not a table name")]
    [InlineData("Orders' OR 1=1 --", "is not a table name")]
    [InlineData("   ", "empty")]
    public void Refuses_other_input(string input, string reason)
    {
        Should.Throw<ArgumentException>(() => TableNameParser.Parse([input], maxTables: 5)).Message.ShouldContain(reason);
    }

    [Fact]
    public void Accepts_the_longest_escaped_two_part_name()
    {
        // 128 closing brackets per part, each escaped as ]]: the longest valid quoted name.
        var part = new string(']', 128);
        var quoted = $"[{part.Replace("]", "]]", StringComparison.Ordinal)}]";

        var parsed = TableNameParser.Parse([$"{quoted}.{quoted}"], maxTables: 5).ShouldHaveSingleItem();

        parsed.Schema.ShouldBe(part);
        parsed.Table.ShouldBe(part);
    }

    [Fact]
    public void Refuses_identifiers_longer_than_sql_server_allows()
    {
        Should.Throw<ArgumentException>(() => TableNameParser.Parse([$"dbo.[{new string('a', 129)}]"], maxTables: 5))
            .Message.ShouldContain("is not a table name"); // ScriptDom enforces the 128-character limit.
    }

    [Fact]
    public void Refuses_too_many_names()
    {
        Should.Throw<ArgumentException>(() => TableNameParser.Parse(["a", "b", "c"], maxTables: 2))
            .Message.ShouldContain("at most 2");
    }

    [Fact]
    public void Refuses_an_empty_list()
    {
        Should.Throw<ArgumentException>(() => TableNameParser.Parse([], maxTables: 5));
    }
}
