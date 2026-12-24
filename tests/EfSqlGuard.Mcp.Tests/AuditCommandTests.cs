using EfSqlGuard.Mcp.Cli;
using Shouldly;

namespace EfSqlGuard.Mcp.Tests;

public sealed class AuditCommandTests : IDisposable
{
    private const string DropColumn = "ALTER TABLE [Orders] DROP COLUMN [Total];";
    private const string Migration = "20260101120000_DropTotal";

    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("ef-sql-guard-");

    public void Dispose() => _folder.Delete(recursive: true);

    [Theory]
    [InlineData("critical", AuditCommand.Failed)]
    [InlineData("LOW", AuditCommand.Failed)]
    [InlineData("never", AuditCommand.Passed)]
    public async Task The_exit_code_follows_the_threshold(string failOn, int expected)
    {
        var (exitCode, output, _) = await RunAsync(Script(DropColumn), "--fail-on", failOn);

        exitCode.ShouldBe(expected);
        output.ShouldContain("ESG002 Critical, line 1");
    }

    [Fact]
    public async Task Findings_below_the_threshold_are_shown_but_pass()
    {
        var script = Script("CREATE INDEX [IX_Orders_Total] ON [Orders] ([Total]);");

        var (exitCode, output, _) = await RunAsync(script, "--fail-on", "critical");

        exitCode.ShouldBe(AuditCommand.Passed);
        output.ShouldContain("ESG004");
    }

    [Theory]
    [InlineData("")]
    [InlineData(" \r\n")]
    [InlineData("CREATE TABLE [Notes] ([Id] int NOT NULL);")]
    public async Task An_empty_or_safe_script_passes(string sql)
    {
        var (exitCode, output, _) = await RunAsync(Script(sql));

        exitCode.ShouldBe(AuditCommand.Passed);
        output.ShouldContain("No unsafe statements found.");
    }

    [Theory]
    [InlineData]
    [InlineData("missing.sql")]
    [InlineData("a.sql", "b.sql")]
    [InlineData("a.sql", "--fail-on")]
    [InlineData("a.sql", "--fail-on", "urgent")]
    [InlineData("a.sql", "--unknown", "x")]
    public async Task Bad_arguments_never_look_like_a_pass(params string[] args)
    {
        var (exitCode, output, error) = await RunAsync(args);

        exitCode.ShouldBe(AuditCommand.NotRun);
        output.ShouldBeEmpty();
        error.ShouldNotBeEmpty();
    }

    [Theory]
    [InlineData("high", AuditCommand.Failed)]
    [InlineData("critical", AuditCommand.Failed)]
    [InlineData("never", AuditCommand.Passed)]
    public async Task A_script_that_does_not_parse_fails_at_every_threshold(string failOn, int expected)
    {
        var (exitCode, output, _) = await RunAsync(Script("ALTER TABEL [Orders] DROP COLUMN [Total];"), "--fail-on", failOn);

        exitCode.ShouldBe(expected);
        output.ShouldContain("ESG000");
    }

    [Theory]
    [InlineData("ALTER LOGIN [app] WITH PASSWORD == 'hunter2-secret';")]
    [InlineData("SELECT 1 'hunter2-secret' 'hunter2-secret';")]
    [InlineData("INSERT INTO [T] VALUES ('x' 'hunter2-secret');")]
    public async Task A_syntax_error_does_not_print_the_text_it_stopped_at(string sql)
    {
        var (_, text, _) = await RunAsync(Script(sql));
        var (_, annotations, _) = await RunGitHubAsync(sql);

        text.ShouldContain("ESG000");
        (text + annotations + File.ReadAllText(Path.Combine(_folder.FullName, "summary.md"))).ShouldNotContain("hunter2");
    }

    [Theory]
    [InlineData("20260101120000_Add Orders")]
    [InlineData("20260101120000_Müşteriler.v2")]
    [InlineData("20260101120000_Bob''s")]
    public async Task Any_migration_name_is_recognised(string id)
    {
        var (_, output, _) = await RunAsync(Script(DropColumn + History(id) + History("20260102120000_AddTax")));

        output.ShouldContain($"line 1 ({id.Replace("''", "'", StringComparison.Ordinal)})");
    }

    [Fact]
    public async Task An_absurdly_long_name_is_cut()
    {
        var (_, output, _) = await RunGitHubAsync($"DROP TABLE [{new string('x', 50_000)}];" + History($"20260101120000_{new string('y', 50_000)}"));

        output.Length.ShouldBeLessThan(2_000);
    }

    [Fact]
    public async Task A_script_over_the_limit_is_not_audited()
    {
        var (exitCode, _, error) = await RunAsync(
            [Script(DropColumn)], new EfSqlGuardOptions { MaxSqlCharacters = 10 });

        exitCode.ShouldBe(AuditCommand.NotRun);
        error.ShouldContain("limit of 10");
    }

    [Fact]
    public async Task No_finding_is_dropped_from_a_long_script()
    {
        var sql = string.Join("\nGO\n", Enumerable.Range(1, 150).Select(i => $"DROP TABLE [T{i}];"));

        var (_, output, _) = await RunAsync(Script(sql));

        output.ShouldContain("150 findings, 150 severe enough to fail.");
    }

    [Fact]
    public async Task GitHub_annotations_point_at_the_migration_class()
    {
        var migrations = _folder.CreateSubdirectory("src").CreateSubdirectory("Migrations");
        File.WriteAllText(Path.Combine(migrations.FullName, $"{Migration}.cs"), string.Empty);
        File.WriteAllText(Path.Combine(migrations.FullName, $"{Migration}.Designer.cs"), string.Empty);

        var (exitCode, output, _) = await RunGitHubAsync(DropColumn + History(Migration));

        exitCode.ShouldBe(AuditCommand.Failed);
        output.ShouldStartWith($"::error file=src/Migrations/{Migration}.cs,line=1,title=ESG002 Critical::");
        output.ShouldContain($"line 1 ({Migration})]");
    }

    [Fact]
    public async Task Each_finding_belongs_to_the_next_migration_recorded()
    {
        const string second = "20260102120000_DropTax";
        var sql = DropColumn + History(Migration) + "ALTER TABLE [Orders] DROP COLUMN [Tax];" + History(second)
            + "DROP TABLE [Orders];";

        var (_, output, _) = await RunAsync(Script(sql));

        output.ShouldContain($"line 1 ({Migration})");
        output.ShouldContain($"({second})");
        output.Split('\n').Count(l => l.StartsWith("ESG", StringComparison.Ordinal) && !l.Contains('(', StringComparison.Ordinal)).ShouldBe(1);
    }

    [Fact]
    public async Task Seed_data_that_looks_like_a_migration_id_is_not_one()
    {
        const string seed = "\nINSERT INTO [Codes] ([Id], [Name])\nVALUES (N'20250101120000_Seed', N'x');";

        var (_, output, _) = await RunAsync(Script(DropColumn + seed + History(Migration)));

        output.ShouldContain($"line 1 ({Migration})");
    }

    // Windows has no line breaks in file names, so this tests the escaping and not a real folder.
    [Fact]
    public void A_path_cannot_start_a_workflow_command() =>
        GitHubReport.Property("a\r\n::error::b, 100%").ShouldBe("a%0D%0A%3A%3Aerror%3A%3Ab%2C 100%25");

    [Fact]
    public async Task Findings_below_the_threshold_are_warnings()
    {
        var (exitCode, output, _) = await RunGitHubAsync(DropColumn, "--fail-on", "never");

        exitCode.ShouldBe(AuditCommand.Passed);
        output.ShouldStartWith("::warning title=ESG002 Critical::");
    }

    [Fact]
    public async Task Names_in_the_script_cannot_forge_a_workflow_command()
    {
        var (_, output, _) = await RunGitHubAsync("DROP TABLE [a\n::notice::forged%0A::notice::again];");

        output.Split('\n').ShouldNotContain(l => l.StartsWith("::notice", StringComparison.Ordinal));
        output.ShouldNotContain("%0A");
        output.ShouldContain("%250A");
    }

    [Fact]
    public async Task The_job_summary_escapes_names_and_keeps_what_was_there()
    {
        var summary = Path.Combine(_folder.FullName, "summary.md");
        File.WriteAllText(summary, "before\n");

        await RunGitHubAsync("DROP TABLE [<img src=x>|![x]](http://example.com)];");

        var text = File.ReadAllText(summary);
        text.ShouldStartWith("before\n## EF SQL Guard");
        text.ShouldContain("| ESG002 | Critical |");
        text.ShouldNotContain("<img");
        text.ShouldNotContain("![x](");
        text.ShouldContain(@"\|");
    }

    [Fact]
    public async Task The_job_summary_stays_short()
    {
        var (_, output, _) = await RunGitHubAsync(string.Join("\nGO\n", Enumerable.Range(1, 250).Select(i => $"DROP TABLE [T{i}];")));

        var text = File.ReadAllText(Path.Combine(_folder.FullName, "summary.md"));
        text.Split('\n').Count(l => l.StartsWith("| ESG", StringComparison.Ordinal)).ShouldBe(100);
        text.ShouldContain("Showing the 100 most severe findings.");
        output.Split('\n').Count(l => l.StartsWith("::", StringComparison.Ordinal)).ShouldBe(100);
        output.ShouldContain("250 findings, 250 severe enough to fail.");
    }

    [Fact]
    public async Task Help_is_not_an_error()
    {
        var (exitCode, output, _) = await RunAsync("--help");

        exitCode.ShouldBe(AuditCommand.Passed);
        output.ShouldContain("--fail-on");
    }

    private static string History(string id) =>
        $"\nGO\n\nINSERT INTO [__EFMigrationsHistory] ([MigrationId], [ProductVersion])\nVALUES (N'{id}', N'10.0.0');\nGO\n\n";

    private string Script(string sql)
    {
        var path = Path.Combine(_folder.FullName, "migration.sql");
        File.WriteAllText(path, sql);
        return path;
    }

    private Task<(int ExitCode, string Output, string Error)> RunGitHubAsync(string sql, params string[] more) =>
        RunAsync([Script(sql), "--format", "github", "--migrations", _folder.FullName, .. more]);

    private Task<(int ExitCode, string Output, string Error)> RunAsync(params string[] args) =>
        RunAsync(args, new EfSqlGuardOptions());

    private async Task<(int ExitCode, string Output, string Error)> RunAsync(string[] args, EfSqlGuardOptions options)
    {
        using var output = new StringWriter { NewLine = "\n" };
        using var error = new StringWriter { NewLine = "\n" };
        var exitCode = await AuditCommand.RunAsync(args, output, error, options, name => name switch
        {
            "GITHUB_WORKSPACE" => _folder.FullName,
            "GITHUB_STEP_SUMMARY" => Path.Combine(_folder.FullName, "summary.md"),
            _ => null,
        });
        return (exitCode, output.ToString(), error.ToString());
    }
}
