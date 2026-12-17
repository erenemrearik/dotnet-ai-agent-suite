namespace EfSqlGuard.Mcp.Tests;

public sealed class SqlServerErrorsTests
{
    private const string Connection = "Server=prod-sql-01;Database=Shop;User Id=sa;Password=x";

    [Fact]
    public void Masks_server_database_and_login_names()
    {
        var message = SqlServerErrors.Redact(
            "The SELECT permission was denied on the object 'Orders', database 'Shop', schema 'dbo'. Server prod-sql-01, login sa.",
            Connection);

        message.ShouldBe(
            "The SELECT permission was denied on the object 'Orders', database '<database>', schema 'dbo'. Server <server>, login <login>.");
    }

    [Fact]
    public void Leaves_words_that_only_contain_a_name()
    {
        SqlServerErrors.Redact("Invalid column name 'ShopId'; same as usual.", Connection)
            .ShouldBe("Invalid column name 'ShopId'; same as usual.");
    }

    [Fact]
    public void Keeps_the_first_errors_and_counts_the_rest()
    {
        var messages = Enumerable.Range(1, 40).Select(i => $"Invalid column name 'C{i}'.").ToList();

        var text = SqlServerErrors.Limit(messages);

        text.ShouldStartWith("Invalid column name 'C1'.");
        text.ShouldContain("'C5'");
        text.ShouldNotContain("'C6'");
        text.ShouldEndWith("(35 more errors omitted.)");
    }

    [Fact]
    public void Shortens_long_messages()
    {
        var text = SqlServerErrors.Limit([new string('x', 5_000)]);

        text.Length.ShouldBe(SqlServerErrors.MaxMessageCharacters + 3);
        text.ShouldEndWith("...");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not a connection string")]
    public void Returns_the_message_unchanged_without_a_usable_connection_string(string? connection)
    {
        SqlServerErrors.Redact("Invalid object name 'dbo.Nope'.", connection).ShouldBe("Invalid object name 'dbo.Nope'.");
    }
}
