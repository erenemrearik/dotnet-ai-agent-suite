using System.Globalization;
using SqlAnalysis.Core.CommandLog;
using SqlAnalysis.Core.Models;

namespace SqlAnalysis.Core.Tests.CommandLog;

/// <summary>TestData/CommandLogs holds what the BrokenShop sample logged with each console formatter.</summary>
public sealed class EfLogAnalyzerTests
{
    private const string Lookup = "SELECT [c].[Name]\nFROM [Customers] AS [c]\nWHERE [c].[Id] = @id";

    private static LogAnalysis Analyze(string log) => new EfLogAnalyzer().Analyze(log.Split('\n'));

    private static LogAnalysis AnalyzeFile(string name) =>
        new EfLogAnalyzer().Analyze(File.ReadLines(Path.Combine(AppContext.BaseDirectory, "TestData", "CommandLogs", name)));

    private static string Entry(string sql, string parameters = "@id='?' (DbType = Int32)") =>
        $"""
        info: Microsoft.EntityFrameworkCore.Database.Command[20101]
              Executed DbCommand (2ms) [Parameters=[{parameters}], CommandType='Text', CommandTimeout='30']
              {sql.Replace("\n", "\n      ", StringComparison.Ordinal)}

        """;

    private static string Times(int count, Func<int, string> entry) =>
        string.Concat(Enumerable.Range(1, count).Select(entry));

    private static string Request(string body) =>
        $"""
        info: Microsoft.AspNetCore.Hosting.Diagnostics[1]
              Request starting HTTP/1.1 GET http://localhost/ - - -
        {body}
        info: Microsoft.AspNetCore.Hosting.Diagnostics[2]
              Request finished HTTP/1.1 GET http://localhost/ - 200 - - 1ms

        """;

    // Log formats -----------------------------------------------------------

    [Theory]
    [InlineData("simple-console.txt", 53, 3, 2)]
    [InlineData("single-line-console.txt", 26, 1, 1)]
    [InlineData("console-with-scopes.txt", 26, 1, 1)]
    [InlineData("json-console.txt", 26, 1, 1)]
    public void Finds_the_n_plus_one_of_the_sample_in_every_console_format(string file, int commands, int requests, int affected)
    {
        var result = AnalyzeFile(file);

        result.CommandCount.ShouldBe(commands);
        result.RequestCount.ShouldBe(requests);
        result.Note.ShouldBeNull();
        var finding = result.Findings.ShouldHaveSingleItem();
        finding.Kind.ShouldBe(LogFindingKind.NPlusOne);
        finding.Severity.ShouldBe(Severity.High);
        finding.Executions.ShouldBe(25);
        finding.RequestsAffected.ShouldBe(affected);
        finding.Endpoint.ShouldBe("HTTP: GET /customers/{id:int}/orders");
        finding.Sql.ShouldBe("SELECT COUNT(*) FROM [OrderLines] AS [o] WHERE [o].[OrderId] = @orderId");
        finding.PrecedingSql.ShouldNotBeNull().ShouldEndWith("FROM [Orders] AS [o] WHERE [o].[CustomerId] = @customerId");
    }

    [Fact]
    public void Reads_log_to_output()
    {
        var log = Times(5, i => $"""
            info: 12/24/2026 10:00:0{i}.123 RelationalEventId.CommandExecuted[20101] (Microsoft.EntityFrameworkCore.Database.Command){' '}
                  Executed DbCommand (1,234ms) [Parameters=[@id='?' (DbType = Int32)], CommandType='Text', CommandTimeout='30']
                  SELECT 1
                  FROM [T]

            """);

        var finding = Analyze(log).Findings.ShouldHaveSingleItem();
        finding.Sql.ShouldBe("SELECT ? FROM [T]");
        finding.TotalMilliseconds.ShouldBe(5 * 1234);
    }

    [Fact]
    public void Reads_serilog_text_where_sql_is_not_indented()
    {
        var log = Times(6, i =>
            $"[10:00:0{i} INF] Executed DbCommand (1ms) [Parameters=[@id='?' (DbType = Int32)], CommandType='Text', CommandTimeout='30']\n{Lookup}\n[10:00:0{i} INF] Something else\n");

        var finding = Analyze(log).Findings.ShouldHaveSingleItem();
        finding.Executions.ShouldBe(6);
        finding.Sql.ShouldBe("SELECT [c].[Name] FROM [Customers] AS [c] WHERE [c].[Id] = @id");
    }

    [Fact]
    public void Reads_a_subquery_in_sql_that_is_not_indented()
    {
        const string sql = "SELECT [o0].[Id], [l].[Id]\nFROM (\n    SELECT TOP(@p) [o].[Id]\n    FROM [Orders] AS [o]\n    WHERE [o].[Id] = @id\n) AS [o0]\nLEFT JOIN [Lines] AS [l] ON [o0].[Id] = [l].[OrderId]\nORDER BY [o0].[Id]";
        var log = Times(5, _ => $"[10:00:00 INF] Executed DbCommand (1ms) [Parameters=[@id='?'], CommandType='Text', CommandTimeout='30']\n{sql}\n");

        Analyze(log).Findings.ShouldHaveSingleItem().Sql.ShouldEndWith("ON [o0].[Id] = [l].[OrderId] ORDER BY [o0].[Id]");
    }

    [Fact]
    public void Reads_serilog_compact_json()
    {
        const string entry = """{"@t":"2026-12-24T10:00:00Z","@mt":"Executed DbCommand ({elapsed}ms) [Parameters=[{parameters}], CommandType='{commandType}', CommandTimeout='{commandTimeout}']{newLine}{commandText}","elapsed":"3","parameters":"@id='?' (DbType = Int32)","commandType":"Text","commandTimeout":30,"newLine":"\n","commandText":"SELECT [c].[Name]\nFROM [Customers] AS [c]\nWHERE [c].[Id] = @id","RequestId":"0HN:1"}""";
        const string endpoint = """{"@t":"2026-12-24T10:00:00Z","@mt":"Executing endpoint '{EndpointName}'","EndpointName":"Shop.Orders.Get (Shop)","RequestId":"0HN:1"}""";

        var finding = Analyze($"{endpoint}\n{Times(5, _ => entry + "\n")}").Findings.ShouldHaveSingleItem();

        finding.Endpoint.ShouldBe("Shop.Orders.Get (Shop)");
        finding.TotalMilliseconds.ShouldBe(15);
    }

    [Fact]
    public void Terminal_colours_are_ignored() =>
        Analyze(Times(5, _ => Entry(Lookup)).Replace("info:", "\e[40m\e[32minfo\e[39m\e[22m\e[49m:", StringComparison.Ordinal))
            .Findings.ShouldHaveSingleItem();

    [Fact]
    public void A_parameter_value_with_a_line_break_does_not_hide_the_command()
    {
        var log = Times(5, i => Entry(Lookup, $"@id='line one\nline {i}' (Size = 4000)"));

        Analyze(log).Findings.ShouldHaveSingleItem().Kind.ShouldBe(LogFindingKind.NPlusOne);
    }

    [Fact]
    public void A_cut_off_entry_does_not_swallow_the_next_ones()
    {
        var log = "info: X[20101]\n      Executed DbCommand (1ms) [Parameters=[@id='\n" + Times(5, _ => Entry(Lookup));

        Analyze(log).CommandCount.ShouldBe(5);
    }

    [Fact]
    public void Commands_logged_before_they_run_are_not_counted_twice()
    {
        var log = Times(5, _ => Entry(Lookup).Replace("Executed DbCommand (2ms)", "Executing DbCommand", StringComparison.Ordinal) + Entry(Lookup));

        Analyze(log).CommandCount.ShouldBe(5);
    }

    // What counts as repetition --------------------------------------------

    [Fact]
    public void Few_repeats_are_not_reported()
    {
        Analyze(Times(EfLogAnalyzer.MinExecutions - 1, _ => Entry(Lookup))).Findings.ShouldBeEmpty();
        Analyze(Times(EfLogAnalyzer.MinExecutions, _ => Entry(Lookup))).Findings.ShouldHaveSingleItem();
    }

    [Fact]
    public void The_same_query_once_in_many_requests_is_not_n_plus_one()
    {
        var result = Analyze(Times(20, _ => Request(Entry(Lookup))));

        result.RequestCount.ShouldBe(20);
        result.Findings.ShouldBeEmpty();
    }

    [Fact]
    public void A_scope_request_id_separates_requests_that_overlap()
    {
        var log = Times(20, i => Entry(Lookup).Replace(
            "      Executed", $"      => ConnectionId:X => RequestPath:/a RequestId:X:{i % 10}\n      Executed", StringComparison.Ordinal));

        var result = Analyze(log);

        result.RequestCount.ShouldBe(10);
        result.Findings.ShouldBeEmpty();
        result.Note.ShouldBeNull();
    }

    [Fact]
    public void Without_a_request_id_overlapping_requests_are_pointed_out()
    {
        const string start = "info: H[1]\n      Request starting HTTP/1.1 GET http://localhost/ - - -\n";

        Analyze(start + start + Entry(Lookup)).Note.ShouldNotBeNull().ShouldContain("IncludeScopes");
    }

    [Fact]
    public void Without_requests_the_finding_says_so()
    {
        var result = Analyze(Times(50, _ => Entry(Lookup)));

        result.RequestCount.ShouldBe(0);
        result.Note.ShouldNotBeNull().ShouldContain("Hosting.Diagnostics");
        var finding = result.Findings.ShouldHaveSingleItem();
        finding.Severity.ShouldBe(Severity.Medium);
        finding.RequestsAffected.ShouldBe(0);
        finding.Message.ShouldContain("possibly in separate requests");
    }

    [Theory]
    [InlineData("@id='7' (DbType = Int32)")]
    [InlineData("")]
    public void The_same_query_with_the_same_values_is_a_duplicate(string parameters) =>
        Analyze(Times(5, _ => Entry(Lookup, parameters))).Findings.ShouldHaveSingleItem().Kind.ShouldBe(LogFindingKind.DuplicateQuery);

    [Fact]
    public void Visible_values_that_change_are_n_plus_one() =>
        Analyze(Times(5, i => Entry(Lookup, $"@id='{i}' (DbType = Int32)"))).Findings.ShouldHaveSingleItem().Kind.ShouldBe(LogFindingKind.NPlusOne);

    [Fact]
    public void Queries_that_differ_only_by_literals_are_one_query()
    {
        var finding = Analyze(Times(5, i => Entry($"SELECT * FROM [T] WHERE [Id] = {i} AND [N] = N'it''s {i}'", ""))).Findings.ShouldHaveSingleItem();

        finding.Kind.ShouldBe(LogFindingKind.NPlusOne);
        finding.Sql.ShouldBe("SELECT * FROM [T] WHERE [Id] = ? AND [N] = ?");
    }

    [Fact]
    public void In_lists_of_different_lengths_are_one_query() =>
        Analyze(Times(5, i => Entry($"SELECT * FROM [T] WHERE [Id] IN ({string.Join(", ", Enumerable.Range(1, i).Select(n => $"@ids{n}"))})")))
            .Findings.ShouldHaveSingleItem().Sql.ShouldBe("SELECT * FROM [T] WHERE [Id] IN (...)");

    [Fact]
    public void Row_by_row_writes_are_reported()
    {
        const string update = "SET IMPLICIT_TRANSACTIONS OFF;\nSET NOCOUNT ON;\nUPDATE [Orders] SET [Status] = @p0\nOUTPUT 1\nWHERE [Id] = @p1;";

        var finding = Analyze(Request(Times(30, _ => Entry(update)))).Findings.ShouldHaveSingleItem();

        finding.Kind.ShouldBe(LogFindingKind.RepeatedWrite);
        finding.Severity.ShouldBe(Severity.High);
        finding.Message.ShouldContain("SaveChanges");
    }

    [Fact]
    public void Stored_procedure_calls_are_not_called_duplicates()
    {
        var finding = Analyze(Times(5, _ => Entry("EXEC dbo.UpdateOrder @id", "@id='1'"))).Findings.ShouldHaveSingleItem();

        finding.Kind.ShouldBe(LogFindingKind.RepeatedProcedure);
        finding.Sql.ShouldBe("EXEC dbo.UpdateOrder @id");
    }

    [Fact]
    public void Commands_of_type_stored_procedure_are_found_in_text_and_json()
    {
        const string text = "info: X[20101]\n      Executed DbCommand (1ms) [Parameters=[@id='1'], CommandType='StoredProcedure', CommandTimeout='30']\n      dbo.UpdateOrder\n";
        const string json = """{"@mt":"Executed DbCommand ({elapsed}ms)","parameters":"@id='1'","commandType":"StoredProcedure","commandText":"dbo.UpdateOrder"}""" + "\n";

        foreach (var entry in (string[])[text, json])
        {
            var finding = Analyze(Times(5, _ => entry)).Findings.ShouldHaveSingleItem();
            finding.Kind.ShouldBe(LogFindingKind.RepeatedProcedure);
            finding.Sql.ShouldBe("EXEC dbo.UpdateOrder");
        }
    }

    [Theory]
    [InlineData("postgresql://app:hunter2@db/shop")]
    [InlineData("app:hunter2@db")]
    [InlineData("Authorization: Bearer hunter2")]
    [InlineData("Login: alice:hunter2")]
    [InlineData("alice hunter2")]
    [InlineData("File: alice:hunter2")]
    [InlineData("Server=db;User=hunter2")]
    public void A_tag_that_may_hold_a_credential_is_left_out(string tag) =>
        Analyze(Times(5, _ => Entry($"-- {tag}\n\n{Lookup}"))).Findings.ShouldHaveSingleItem().Tag.ShouldBeNull();

    [Fact]
    public void A_long_cut_off_header_is_not_read_again_for_every_line()
    {
        var log = "Executed DbCommand (1ms) [Parameters=[@id='" + new string('x', 20_000_000) + string.Concat(Enumerable.Repeat("\nline", 199));

        var before = GC.GetAllocatedBytesForCurrentThread();
        Analyze(log).CommandCount.ShouldBe(0);
        (GC.GetAllocatedBytesForCurrentThread() - before).ShouldBeLessThan(500_000_000);
    }

    [Fact]
    public void Queries_that_differ_in_a_hidden_word_stay_apart() =>
        Analyze(Times(4, _ => Entry("SELECT * FROM T WHERE A = B") + Entry("SELECT * FROM T WHERE A = C"))).Findings.ShouldBeEmpty();

    [Fact]
    public void Queries_that_differ_in_an_ambiguous_quoted_name_stay_apart() =>
        Analyze(Entry("SELECT \"Id\" FROM \"Orders\"") + Entry("SELECT \"Amount\" FROM \"Payments\"")
            + Times(4, i => Entry($"SELECT \"C{i}\" FROM \"T{i}\""))).Findings.ShouldBeEmpty();

    [Fact]
    public void Unindented_queries_that_differ_after_the_first_columns_stay_apart()
    {
        static string Query(string table) =>
            "[10:00:00 INF] Executed DbCommand (1ms) [Parameters=[@id='?'], CommandType='Text', CommandTimeout='30']\n"
            + $"SELECT [t].[Id],\n[t].[Name]\nFROM [{table}] AS [t]\n";

        Analyze(Times(4, _ => Query("A") + Query("B"))).Findings.ShouldBeEmpty();
        Analyze(Times(5, _ => Query("A"))).Findings.ShouldHaveSingleItem().Sql.ShouldBe("SELECT [t].[Id], ...");
    }

    [Theory]
    [InlineData("$1 ")]
    [InlineData("-- SELECT ")]
    [InlineData("[a] ")]
    [InlineData("ARRAY[")]
    [InlineData("/* ")]
    public void Long_sql_is_scanned_in_linear_time(string part)
    {
        var log = Entry("SELECT " + string.Concat(Enumerable.Repeat(part, 1_000_000)));

        var watch = System.Diagnostics.Stopwatch.StartNew();
        Analyze(log).CommandCount.ShouldBe(1);
        watch.Elapsed.ShouldBeLessThan(TimeSpan.FromSeconds(20));
    }

    [Theory]
    [InlineData("SELECT TOP(@p) [o].[Id], CAST([o].[Total] AS decimal(18,2)) FROM [Orders] AS [o] WHERE DATEPART(year, [o].[CreatedAt]) = @y AND [o].[Name] LIKE @n ESCAPE N'\\' ORDER BY [o].[Id] DESC",
        "SELECT TOP(@p) [o].[Id], CAST([o].[Total] AS decimal(?,?)) FROM [Orders] AS [o] WHERE DATEPART(year, [o].[CreatedAt]) = @y AND [o].[Name] LIKE @n ESCAPE ? ORDER BY [o].[Id] DESC")]
    [InlineData("SELECT o.id, o.name FROM shop.orders AS o WHERE o.id = @p", "SELECT o.id, o.name FROM shop.orders AS o WHERE o.id = @p")]
    [InlineData("SELECT CASE WHEN EXISTS (SELECT 1 FROM [T] AS [t]) THEN CAST(1 AS bit) ELSE CAST(0 AS bit) END",
        "SELECT CASE WHEN EXISTS (SELECT ? FROM [T] AS [t]) THEN CAST(? AS bit) ELSE CAST(? AS bit) END")]
    public void Sql_that_ef_core_writes_stays_readable(string sql, string shown) =>
        Analyze(Times(5, _ => Entry(sql, "@p='?', @y='?' (DbType = Int32), @n=NULL"))).Findings.ShouldHaveSingleItem().Sql.ShouldBe(shown);

    [Fact]
    public void Migration_statements_are_ignored() =>
        Analyze(Times(9, _ => Entry("CREATE INDEX [IX] ON [T] ([A]);", ""))).Findings.ShouldBeEmpty();

    // Results ---------------------------------------------------------------

    [Theory]
    [InlineData("-- Orders page\n\n" + Lookup, "Orders page")]
    [InlineData("/* Orders page */ " + Lookup, "Orders page")]
    [InlineData("-- File: C:\\Shop\\Orders.cs:21\n\n" + Lookup, "File: C:\\Shop\\Orders.cs:21")]
    [InlineData("-- Orders of 'someone'\n\n" + Lookup, "Orders of ?")]
    [InlineData("-- Orders page SELECT [c].[Name] FROM [Customers] AS [c] WHERE [c].[Id] = @id", null)] // Where it ends is a guess.
    public void A_query_tag_is_reported_apart_from_the_sql(string sql, string? tag)
    {
        var finding = Analyze(Times(5, _ => Entry(sql))).Findings.ShouldHaveSingleItem();

        finding.Tag.ShouldBe(tag);
        finding.Sql.ShouldStartWith("SELECT [c].[Name] FROM");
    }

    [Fact]
    public void Values_never_reach_the_result()
    {
        var log = Entry("SELECT * FROM [A] WHERE [E] = 'secret-0'") + Times(5, i => Entry(
            $"SELECT * FROM [T] WHERE [E] = N'secret-{i}' AND [H] = 0xSECRET{i} AND [P] = @p /* c */ AND [X] = 'secret unterminated",
            $"@p='secret-{i}' (Size = 100)"));

        var result = Analyze(log);

        result.Findings.ShouldHaveSingleItem();
        System.Text.Json.JsonSerializer.Serialize(result).ShouldNotContain("secret", Case.Insensitive);
    }

    [Theory]
    [InlineData("SELECT * FROM [T] -- filter WHERE [P] = 'secret'")]
    [InlineData("SELECT * FROM [T]\n-- WHERE [P] = 'secret'\nWHERE [P] = @p")]
    [InlineData("SELECT * FROM Users WHERE Password = \"secret\"")]
    [InlineData("SELECT * FROM Users WHERE Password IN (\"secret\")")]
    [InlineData("/* \"secret\" */ SELECT * FROM Users")]
    [InlineData("SELECT * FROM Users WHERE [P] IS NOT DISTINCT FROM \"secret\"")]
    [InlineData("SELECT [P] IS DISTINCT FROM \"secret\" AS changed FROM [Users]")]
    [InlineData("SELECT [P] IS NOT DISTINCT /* c */ FROM \"secret\" AS same FROM [Users]")]
    [InlineData("SELECT * FROM Users WHERE [P] = TRIM('x' FROM \"secret\")")]
    [InlineData("/* Server=db;User Id=app;Password=secret; */ SELECT * FROM Users")]
    [InlineData("-- password: secret\n\nSELECT * FROM Users")]
    [InlineData("-- SELECT customer's data SELECT * FROM [Users] WHERE [Password] = 'secret'")]
    [InlineData("-- it's old SELECT * FROM [Users] WHERE [Password] = 'a [secret] b'")]
    [InlineData("SELECT $$secret$$ FROM \"T\" AS t")]
    [InlineData("SELECT $q$it's [secret]$q$ FROM \"T\" AS t")]
    [InlineData("SELECT * FROM `T` WHERE `A` = 'it\\'s [secret]'")]
    [InlineData("SELECT E'it\\'s [secret]'")]
    [InlineData("SELECT * FROM T WHERE A = \"it\\\"s [secret]\"")]
    [InlineData("SELECT * FROM T WHERE A LIKE E'x\\' ESCAPE '\\' [secret]'")]
    [InlineData("SELECT q'(it's [secret])' FROM T")]
    [InlineData("SELECT * FROM t WHERE a = ANY (ARRAY['secret', 'b'])")]
    [InlineData("SELECT * FROM t WHERE a = ANY (ARRAY [['x'], [secret]])")]
    [InlineData("SELECT * FROM t WHERE a = ANY (x ['secret'])")]
    [InlineData("SELECT[O'Brien] FROM [Users] WHERE [Password] = 'secret()'")]
    [InlineData("SELECT[O'Brien], [O'Neil] FROM [Users] WHERE [Password] = 'secret()'")]
    [InlineData("SELECT[O\"Brien] FROM [Users] WHERE [Password] = \"secret()\"")]
    [InlineData("SELECT * FROM t # it's old\nWHERE a = 'secret()'")]
    [InlineData("SELECT * FROM users # user's lookup\nWHERE password = 'secret()' # user's filter")]
    [InlineData("SELECT * FROM users #user's lookup\nWHERE password = '[secret]' #user's filter")]
    [InlineData("SELECT * FROM users WHERE secret(1) = 1")]
    [InlineData("SELECT secret FROM [T]")]
    [InlineData("SELECT /* outer /* inner */ user's note */ 'secret' FROM [T]")]
    public void Text_in_unusual_sql_never_reaches_the_result(string sql) =>
        System.Text.Json.JsonSerializer.Serialize(Analyze(Times(5, _ => Entry(sql)))).ShouldNotContain("secret");

    [Theory]
    [InlineData("[Authentication] Password=secret")]
    [InlineData("(Password=secret)")]
    [InlineData("with password=secret")]
    [InlineData("SET Password=secret")]
    [InlineData("SET PASSWORD: secret")]
    [InlineData("WITH password secret")]
    [InlineData("ON host.secret")]
    [InlineData("SET PASSWORD=@secret")]
    [InlineData("SET @secret")]
    [InlineData("FROM secret")]
    [InlineData("AND secret(1)")]
    [InlineData("-- secret")]
    [InlineData("Password: secret")]
    public void Any_line_after_unindented_sql_is_kept_out_of_the_result(string line)
    {
        const string header = "[10:00:00 INF] Executed DbCommand (1ms) [Parameters=[@id='?'], CommandType='Text', CommandTimeout='30']\n";

        var result = Analyze($"{header}SELECT 1\n{line}\n" + Times(5, _ => $"{header}{Lookup}\n{line}\n"));

        result.Findings.ShouldHaveSingleItem().Executions.ShouldBe(5);
        System.Text.Json.JsonSerializer.Serialize(result).ShouldNotContain("secret");
    }

    [Fact]
    public void Output_in_place_of_missing_sql_never_reaches_the_result()
    {
        const string header = "[10:00:00 INF] Executed DbCommand (1ms) [Parameters=[@id='?'], CommandType='Text', CommandTimeout='30']\n";

        var result = Analyze($"{header}Password: secret\n" + Times(5, _ => header + Lookup + "\n"));

        result.Findings.ShouldHaveSingleItem().PrecedingSql.ShouldBeNull();
        System.Text.Json.JsonSerializer.Serialize(result).ShouldNotContain("secret");
    }

    [Fact]
    public void A_duplicate_in_one_request_does_not_hide_n_plus_one_in_another()
    {
        var log = Request(Times(10, _ => Entry(Lookup, "@id='1'"))) + Request(Times(8, i => Entry(Lookup, $"@id='{i}'")));

        Analyze(log).Findings.Select(f => (f.Kind, f.Executions, f.RequestsAffected))
            .ShouldBe([(LogFindingKind.DuplicateQuery, 10, 1), (LogFindingKind.NPlusOne, 8, 1)]);
    }

    [Fact]
    public void Lower_case_sql_that_is_not_indented_is_found()
    {
        var log = Times(5, _ => "[10:00:00 INF] Executed DbCommand (1ms) [Parameters=[@id='?'], CommandType='Text', CommandTimeout='30']\nselect * from t\nwhere id = @id\n");

        Analyze(log).Findings.ShouldHaveSingleItem().Sql.ShouldBe("select * from t ...");
    }

    [Theory]
    [InlineData("SELECT o.\"Id\" FROM \"Orders\" AS o WHERE o.\"Id\" = @p")]
    [InlineData("SELECT \"o\".\"Id\" FROM \"Orders\" AS \"o\" WHERE \"o\".\"Id\" = @p")]
    public void Quoted_names_of_other_providers_are_kept(string sql) =>
        Analyze(Times(5, _ => Entry(sql))).Findings.ShouldHaveSingleItem().Sql.ShouldBe(sql);

    [Fact]
    public void Other_output_after_unindented_sql_never_reaches_the_result()
    {
        const string header = "[10:00:00 INF] Executed DbCommand (1ms) [Parameters=[@id='?' (DbType = Int32)], CommandType='Text', CommandTimeout='30']\n";
        var log = $"{header}SELECT 1\n   at Login(secret)\nPassword=secret\n" + Times(5, _ => $"{header}{Lookup}\nuser secret signed in\n");

        var result = Analyze(log);

        var finding = result.Findings.ShouldHaveSingleItem();
        finding.Executions.ShouldBe(5);
        finding.PrecedingSql.ShouldBe("SELECT ?");
        System.Text.Json.JsonSerializer.Serialize(result).ShouldNotContain("secret");
    }

    [Fact]
    public void Other_output_after_indented_sql_never_reaches_the_result()
    {
        var log = Entry("SELECT 1\nPassword=secret") + Times(5, _ => Entry(Lookup + "\nPassword=secret"));

        var result = Analyze(log);

        result.Findings.ShouldHaveSingleItem().Sql.ShouldBe("SELECT [c].[Name] FROM [Customers] AS [c] WHERE [c].[Id] = @id");
        System.Text.Json.JsonSerializer.Serialize(result).ShouldNotContain("secret");
    }

    [Theory]
    [InlineData("FROM [Password=secret]")]
    [InlineData("FROM secret")]
    [InlineData("SET PASSWORD: secret")]
    public void Output_that_looks_like_sql_after_indented_sql_never_reaches_the_result(string line)
    {
        var result = Analyze(Entry($"SELECT 1\n{line}") + Times(5, _ => Entry($"{Lookup}\n{line}")));

        result.Findings.ShouldHaveSingleItem();
        System.Text.Json.JsonSerializer.Serialize(result).ShouldNotContain("secret");
    }

    [Fact]
    public void A_command_in_between_is_not_skipped_when_naming_the_preceding_one() =>
        Analyze(Entry("SELECT 1 FROM [A]") + Entry("CREATE TABLE [B] ([Id] int)") + Times(5, _ => Entry(Lookup)))
            .Findings.ShouldHaveSingleItem().PrecedingSql.ShouldBeNull();

    [Fact]
    public void Numeric_durations_in_json_are_counted() =>
        Analyze(Times(5, _ => """{"@mt":"Executed DbCommand ({elapsed}ms)","elapsed":12.5,"parameters":"@id='?'","commandText":"SELECT 1 FROM [T]"}""" + "\n"))
            .Findings.ShouldHaveSingleItem().TotalMilliseconds.ShouldBe(60);

    [Fact]
    public void Many_parameters_and_lines_are_read_quickly()
    {
        var parameters = string.Join(", ", Enumerable.Range(0, 20_000).Select(i => $"@x{i}='?'"));
        var log = $"[10:00:00 INF] Executed DbCommand (1ms) [Parameters=[{parameters}], CommandType='Text', CommandTimeout='30']\nSELECT 1\n"
            + string.Concat(Enumerable.Range(0, 20_000).Select(i => $"OR [A] = @x{i}\n"));

        var watch = System.Diagnostics.Stopwatch.StartNew();
        Analyze(log).CommandCount.ShouldBe(1);
        watch.Elapsed.ShouldBeLessThan(TimeSpan.FromSeconds(10));
    }

    [Fact]
    public void Hand_written_queries_that_differ_after_the_shown_part_stay_apart() =>
        Analyze(Times(4, _ => Entry("SELECT\n  a.Id\nFROM A") + Entry("SELECT\n  b.Id\nFROM B"))).Findings.ShouldBeEmpty();

    [Fact]
    public void Repeats_before_and_after_an_overlap_are_counted_together()
    {
        const string start = "info: H[1]\n      Request starting HTTP/1.1 GET http://localhost/ - - -\n";
        var four = Times(4, _ => Entry(Lookup));

        Analyze(start + four + start + four).Findings.ShouldHaveSingleItem().Executions.ShouldBe(8);
    }

    [Fact]
    public void Repeats_outside_an_overlap_are_not_added_to_those_in_it()
    {
        const string start = "info: H[1]\n      Request starting HTTP/1.1 GET http://localhost/ - - -\n";
        const string finish = "info: H[2]\n      Request finished HTTP/1.1 GET http://localhost/ - 200 - - 1ms\n";
        var overlap = start + start + Times(3, _ => Entry(Lookup)) + finish + finish;

        Analyze(Entry(Lookup) + start + Times(4, _ => Entry(Lookup)) + start + finish + finish).Findings.ShouldBeEmpty();
        Analyze(overlap + overlap).Findings.ShouldBeEmpty();
    }

    [Theory]
    [InlineData("/*\nAll orders of a customer\n*/ SELECT [o].[Id]\nFROM [Orders] AS [o]")]
    [InlineData("/* All orders /* of a\ncustomer */ it's\n*/\nSELECT [o].[Id]\nFROM [Orders] AS [o]")]
    public void Comments_over_several_lines_do_not_hide_a_repetition(string sql)
    {
        const string header = "[10:00:00 INF] Executed DbCommand (1ms) [Parameters=[@id='?'], CommandType='Text', CommandTimeout='30']\n";

        Analyze(Times(5, _ => Entry(sql))).Findings.ShouldHaveSingleItem().Sql.ShouldBe("SELECT [o].[Id] FROM [Orders] AS [o]");
        Analyze(Times(5, _ => $"{header}{sql}\n")).Findings.ShouldHaveSingleItem().Sql.ShouldBe("SELECT [o].[Id] FROM [Orders] AS [o]");
    }

    [Fact]
    public void Text_after_a_comment_over_several_lines_never_reaches_the_result() =>
        System.Text.Json.JsonSerializer.Serialize(Analyze(Times(5, _ => Entry("SELECT 1 /* a\nsecret */ FROM secret\n/* b\n*/ PASSWORD: secret"))))
            .ShouldNotContain("secret");

    [Fact]
    public void The_preceding_query_of_another_overlap_is_not_named()
    {
        const string start = "info: H[1]\n      Request starting HTTP/1.1 GET http://localhost/ - - -\n";
        const string finish = "info: H[2]\n      Request finished HTTP/1.1 GET http://localhost/ - 200 - - 1ms\n";

        Analyze(start + start + Entry("SELECT 1 FROM [A]") + finish + finish + start + start + Times(5, _ => Entry(Lookup)))
            .Findings.ShouldHaveSingleItem().PrecedingSql.ShouldBeNull();
    }

    [Theory]
    [InlineData("?", "?, ?")]
    [InlineData("$1", "$1, $2")]
    public void Lists_of_positional_parameters_are_one_query(string one, string two) =>
        Analyze(Times(3, _ => Entry($"SELECT * FROM [T] WHERE [Id] IN ({one})") + Entry($"SELECT * FROM [T] WHERE [Id] IN ({two})")))
            .Findings.ShouldHaveSingleItem().Executions.ShouldBe(6);

    [Fact]
    public void Lists_with_a_different_number_of_positional_parameters_are_not_duplicates() =>
        Analyze(Times(3, _ => Entry("SELECT * FROM [T] WHERE [Id] IN (?)", "") + Entry("SELECT * FROM [T] WHERE [Id] IN (?, ?)", "")))
            .Findings.ShouldHaveSingleItem().Kind.ShouldBe(LogFindingKind.NPlusOne);

    [Theory]
    [InlineData("SELECT $$/*$$")]
    [InlineData("SELECT 1 /* a")]
    [InlineData("SELECT \"/*\"")]
    [InlineData("/* a */ SELECT $$/*$$")]
    [InlineData("/* a\n*/ SELECT $$/*$$")]
    [InlineData("-- /*")]
    public void Output_after_what_looks_like_an_open_comment_never_reaches_the_result(string sql)
    {
        const string header = "[10:00:00 INF] Executed DbCommand (1ms) [Parameters=[@id='?'], CommandType='Text', CommandTimeout='30']\n";
        const string output = "Password: [secret]\n*/ [secret]\nFROM [T] AS secret";

        foreach (var entry in (string[])[Entry($"{sql}\n{output}"), $"{header}{sql}\n{output}\n"])
        {
            System.Text.Json.JsonSerializer.Serialize(Analyze(Times(5, _ => entry) + Times(5, _ => Entry(Lookup)))).ShouldNotContain("secret");
        }
    }

    [Fact]
    public void System_functions_in_a_list_stay_apart() =>
        Analyze(Times(3, _ => Entry("SELECT * FROM [T] WHERE [Id] IN (@@SPID)") + Entry("SELECT * FROM [T] WHERE [Id] IN (@@ROWCOUNT)")
                + Entry("SELECT * FROM [T] WHERE [Id] IN ($IDENTITY)") + Entry("SELECT * FROM [T] WHERE [Id] IN ($ROWGUID)")))
            .Findings.ShouldBeEmpty();

    [Fact]
    public void Names_that_look_like_a_list_stay_apart() =>
        Analyze(Times(3, _ => Entry("SELECT [IN (@a)] FROM [T]", "") + Entry("SELECT [IN (@b)] FROM [T]", ""))).Findings.ShouldBeEmpty();

    [Theory]
    [InlineData("IN (1, 2)", "IN (...)")]
    [InlineData("IN (N'a', @p)", "IN (...)")]
    [InlineData("IN (SELECT [o].[Id] FROM [O] AS [o])", "IN (SELECT [o].[Id] FROM [O] AS [o])")]
    [InlineData("IN (@p, [o].[Id])", "IN (@p, [o].[Id])")]
    public void Only_lists_of_values_are_shortened(string list, string shown) =>
        Analyze(Times(5, _ => Entry($"SELECT * FROM [T] WHERE [Id] {list}"))).Findings.ShouldHaveSingleItem()
            .Sql.ShouldBe($"SELECT * FROM [T] WHERE [Id] {shown}");

    [Fact]
    public void Queries_that_differ_after_a_text_with_a_line_break_stay_apart()
    {
        static string Query(int id) =>
            "[10:00:00 INF] Executed DbCommand (1ms) [Parameters=[], CommandType='Text', CommandTimeout='30']\n"
            + $"SELECT * FROM [T] WHERE [N] = 'it''s\nsecond line' AND [C{id}] = 1\n";

        Analyze(Times(4, _ => Query(1) + Query(2))).Findings.ShouldBeEmpty();
        Analyze(Times(5, _ => Query(1))).Findings.ShouldHaveSingleItem();
    }

    [Fact]
    public void Unindented_sql_whose_first_line_is_indented_is_read_whole()
    {
        static string Query(string table) =>
            $"[10:00:00 INF] Executed DbCommand (1ms) [Parameters=[@id='?'], CommandType='Text', CommandTimeout='30']\n  SELECT *\nFROM [{table}]\n";

        Analyze(Times(4, _ => Query("A") + Query("B"))).Findings.ShouldBeEmpty();
        Analyze(Times(5, _ => Query("A"))).Findings.ShouldHaveSingleItem().Sql.ShouldBe("SELECT * FROM [A]");
    }

    [Fact]
    public void A_request_id_in_a_message_is_not_the_scope()
    {
        const string start = "info: H[1]\n      Request starting HTTP/1.1 GET http://localhost/ - - -\n";
        const string message = "info: App[0]\n      Calling the API with RequestId:external\n";

        var result = Analyze(message + "      " + start.TrimStart() + start + message + Times(5, _ => Entry(Lookup)));

        result.RequestCount.ShouldBe(0);
        result.Note.ShouldNotBeNull().ShouldContain("overlap");
    }

    [Fact]
    public void Temporary_tables_are_shown() =>
        Analyze(Times(5, _ => Entry("SELECT * FROM #ids AS i WHERE i.Id = @p"))).Findings.ShouldHaveSingleItem()
            .Sql.ShouldBe("SELECT * FROM #ids AS i WHERE i.Id = @p");

    [Fact]
    public void Output_after_indented_sql_does_not_hide_a_repetition() =>
        Analyze(Times(5, i => Entry($"{Lookup}\nProcessing customer {i}"))).Findings.ShouldHaveSingleItem().Executions.ShouldBe(5);

    [Fact]
    public void In_lists_that_split_their_values_differently_are_not_duplicates() =>
        Analyze(Times(3, _ => Entry("SELECT * FROM [T] WHERE [A] IN (1, 2) AND [B] IN (3)", "") + Entry("SELECT * FROM [T] WHERE [A] IN (1) AND [B] IN (2, 3)", "")))
            .Findings.ShouldHaveSingleItem().Kind.ShouldBe(LogFindingKind.NPlusOne);

    [Theory]
    [InlineData("FOR JSON PATH", "FOR JSON PATH")]
    [InlineData("FOR XML AUTO", "FOR XML AUTO")]
    [InlineData("OPTION (RECOMPILE)", "OPTION (RECOMPILE)")]
    public void Clauses_at_the_end_of_unindented_sql_are_read(string clause, string shown)
    {
        static string Query(string end) =>
            $"[10:00:00 INF] Executed DbCommand (1ms) [Parameters=[@id='?'], CommandType='Text', CommandTimeout='30']\n{Lookup}\n{end}";

        Analyze(Times(4, _ => Query($"{clause}\n") + Query(string.Empty))).Findings.ShouldBeEmpty();
        Analyze(Times(5, _ => Query($"{clause}\n"))).Findings.ShouldHaveSingleItem().Sql.ShouldEndWith(shown);
    }

    [Fact]
    public void In_lists_with_other_parameters_are_not_duplicates() =>
        Analyze(Times(3, _ => Entry("SELECT * FROM [T] WHERE [Id] IN (@a)", "@a='1', @b='2'") + Entry("SELECT * FROM [T] WHERE [Id] IN (@b)", "@a='1', @b='2'")))
            .Findings.ShouldHaveSingleItem().Kind.ShouldBe(LogFindingKind.NPlusOne);

    [Fact]
    public void Commands_of_overlapping_requests_belong_to_none_until_all_finish()
    {
        const string start = "info: H[1]\n      Request starting HTTP/1.1 GET http://localhost/ - - -\n";
        const string finish = "info: H[2]\n      Request finished HTTP/1.1 GET http://localhost/ - 200 - - 1ms\n";

        var result = Analyze(start + start + finish + Times(30, _ => Entry(Lookup)) + finish + Request(Times(25, _ => Entry(Lookup))));

        result.Findings.Select(f => (f.Severity, f.Executions, f.RequestsAffected))
            .ShouldBe([(Severity.High, 25, 1), (Severity.Medium, 30, 0)]);
        result.Note.ShouldNotBeNull().ShouldContain("overlap");
    }

    [Fact]
    public void Many_requests_do_not_keep_their_commands_in_memory()
    {
        // Each command is about 20,000 characters; all of them would be over 400 MB.
        static IEnumerable<string> Lines()
        {
            var column = new string('x', 20_000);
            for (var i = 0; i < 10_000; i++)
            {
                yield return "info: X[20101]";
                yield return $"      => RequestId:r{i}";
                yield return "      Executed DbCommand (1ms) [Parameters=[@id='?'], CommandType='Text', CommandTimeout='30']";
                yield return $"      SELECT [{column}] FROM [T{i}]";
            }

            GC.Collect();
            GC.GetTotalMemory(forceFullCollection: true).ShouldBeLessThan(200_000_000);
        }

        new EfLogAnalyzer().Analyze(Lines()).CommandCount.ShouldBe(10_000);
    }

    [Fact]
    public void Whole_log_counts_do_not_hide_a_request()
    {
        var result = Analyze(Times(30, _ => Entry(Lookup)) + Request(Times(25, _ => Entry(Lookup))));

        result.Findings.Select(f => (f.Severity, f.Executions, f.RequestsAffected))
            .ShouldBe([(Severity.High, 25, 1), (Severity.Medium, 30, 0)]);
    }

    [Fact]
    public void Json_request_ids_are_found_however_the_json_is_spaced()
    {
        var log = Times(20, i => $$"""{"@mt": "Executed DbCommand ({elapsed}ms)", "commandText": "SELECT 1 FROM [T]", "RequestId": "r{{i % 10}}"}""" + "\n");

        var result = Analyze(log);

        result.RequestCount.ShouldBe(10);
        result.Findings.ShouldBeEmpty();
    }

    [Fact]
    public void Serilog_compact_json_without_request_ids_still_shows_requests()
    {
        const string request = """
            {"@t":"2026-12-24T10:00:00Z","@mt":"Request starting {Protocol} {Method} {Scheme}://{Host}{PathBase}{Path}{QueryString} - {ContentType} {ContentLength}"}
            {"@t":"2026-12-24T10:00:00Z","@mt":"Executed DbCommand ({elapsed}ms)","elapsed":"3","parameters":"@id='?'","commandText":"SELECT 1 FROM [T] WHERE [Id] = @id"}
            {"@t":"2026-12-24T10:00:00Z","@mt":"Request finished {Protocol} {Method} {Scheme}://{Host}{PathBase}{Path}{QueryString} - {StatusCode}"}

            """;

        var result = Analyze(Times(5, _ => request));

        result.RequestCount.ShouldBe(5);
        result.Findings.ShouldBeEmpty();
    }

    [Theory]
    [InlineData("WITH [Update] AS (SELECT [Id] FROM [T]) UPDATE [Update] SET [S] = @p", LogFindingKind.RepeatedWrite)]
    [InlineData(";WITH [t] AS (SELECT [Id] FROM [T]) DELETE FROM [t] WHERE [Id] = @p", LogFindingKind.RepeatedWrite)]
    [InlineData("WITH [t] AS (SELECT [Id] FROM [T]) SELECT * FROM [t] WHERE [Id] = @p", LogFindingKind.NPlusOne)]
    public void A_cte_counts_as_what_its_statement_does(string sql, LogFindingKind kind) =>
        Analyze(Times(5, _ => Entry(sql))).Findings.ShouldHaveSingleItem().Kind.ShouldBe(kind);

    [Theory]
    [InlineData("HTTP: GET /customers/{id:int}/orders", true)]
    [InlineData("HTTP: GET, POST /files/{*path}", true)]
    [InlineData("/Orders/Index", true)]
    [InlineData("Shop.Controllers.OrdersController.Get (Shop.Api)", true)]
    [InlineData("Server=db;User Id=app;Password=secret", false)]
    [InlineData("https://app:secret@host/orders", false)]
    [InlineData("/orders?key=secret", false)]
    [InlineData("password: secret", false)]
    public void Only_names_of_routes_pages_and_actions_are_shown_as_endpoint(string name, bool isShown)
    {
        var commands = Times(5, _ => Entry(Lookup));
        var json = $$"""{"@mt":"Executing endpoint '{EndpointName}'","EndpointName":"{{name}}"}""" + "\n";

        foreach (var entry in (string[])[$"info: E[0]\n      Executing endpoint '{name}'\n", json])
        {
            Analyze(Request(entry + commands)).Findings.ShouldHaveSingleItem().Endpoint.ShouldBe(isShown ? name : null);
        }
    }

    [Theory]
    [InlineData("TOP (1)")]
    [InlineData("TOP(@p)")]
    [InlineData("TOP 5 PERCENT")]
    public void Unindented_queries_that_differ_after_top_stay_apart(string top)
    {
        string Query(string table) =>
            "[10:00:00 INF] Executed DbCommand (1ms) [Parameters=[@id='?'], CommandType='Text', CommandTimeout='30']\n"
            + $"SELECT {top}\n    [Id]\nFROM [{table}]\n";

        Analyze(Times(4, _ => Query("A") + Query("B"))).Findings.ShouldBeEmpty();
    }

    [Fact]
    public void A_long_endpoint_name_is_cut()
    {
        var log = Request($"info: E[0]\n      Executing endpoint '/{new string('e', 5000)}'\n" + Times(5, _ => Entry(Lookup)));

        Analyze(log).Findings.ShouldHaveSingleItem().Endpoint.ShouldNotBeNull().Length.ShouldBeLessThan(210);
    }

    [Fact]
    public void Long_sql_and_many_findings_are_cut()
    {
        var log = Times(12, q => Times(5 + q, _ => Entry($"SELECT [C{q}], [{new string('x', 1000)}] FROM [T]")));

        var result = Analyze(log);

        result.Truncated.ShouldBeTrue();
        result.Findings.Count.ShouldBe(10);
        result.Findings[0].Executions.ShouldBe(17);
        result.Findings.ShouldAllBe(f => f.Sql.Length < 410);
    }

    [Theory]
    [InlineData("")]
    [InlineData("info: X[0]\n      hello\n{not json\n{\"Message\":5}\n[1,2]")]
    public void A_log_without_commands_explains_how_to_get_them(string log)
    {
        var result = Analyze(log);

        result.CommandCount.ShouldBe(0);
        result.Note.ShouldNotBeNull().ShouldContain("Microsoft.EntityFrameworkCore.Database.Command");
    }

    [Fact]
    public void A_large_log_is_read_quickly()
    {
        var lines = Times(50_000, i => Entry(Lookup, string.Create(CultureInfo.InvariantCulture, $"@id='{i}'"))).Split('\n');

        var watch = System.Diagnostics.Stopwatch.StartNew();
        new EfLogAnalyzer().Analyze(lines).CommandCount.ShouldBe(50_000);
        watch.Elapsed.ShouldBeLessThan(TimeSpan.FromSeconds(20));
    }
}
