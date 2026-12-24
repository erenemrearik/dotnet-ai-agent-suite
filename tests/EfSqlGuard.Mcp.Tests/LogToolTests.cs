using System.Text.Json;
using ModelContextProtocol.Protocol;

namespace EfSqlGuard.Mcp.Tests;

public sealed class LogToolTests
{
    private static readonly string SampleLog = Path.Combine(AppContext.BaseDirectory, "TestData", "simple-console.txt");

    private static string Text(CallToolResult result) =>
        string.Concat(result.Content.OfType<TextContentBlock>().Select(t => t.Text));

    [Theory]
    [InlineData("logPath")]
    [InlineData("logText")]
    public async Task Finds_the_loop_in_a_file_or_in_text(string argument)
    {
        await using var server = await InMemoryServer.StartAsync();
        var value = argument == "logPath" ? SampleLog : await File.ReadAllTextAsync(SampleLog, TestContext.Current.CancellationToken);

        var result = await server.CallAsync("analyze_ef_log", argument, value);

        result.IsError.ShouldNotBe(true, Text(result));
        var finding = JsonElement.Parse(Text(result)).GetProperty("findings")[0];
        finding.GetProperty("kind").GetString().ShouldBe("NPlusOne");
        finding.GetProperty("executions").GetInt32().ShouldBe(25);
    }

    [Fact]
    public async Task A_log_that_is_still_being_written_can_be_read()
    {
        var path = Path.Combine(Path.GetTempPath(), $"ef-sql-guard-{Guid.NewGuid():N}.log");
        try
        {
            await using var writer = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read);
            await using var server = await InMemoryServer.StartAsync();

            var result = await server.CallAsync("analyze_ef_log", "logPath", path);

            result.IsError.ShouldNotBe(true, Text(result));
            Text(result).ShouldContain("\"commandCount\":0");
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Theory]
    [InlineData("app.log")]
    [InlineData(@"\\server\share\app.log")]
    [InlineData("//server/share/app.log")]
    [InlineData(@"\\.\pipe\app")]
    [InlineData("/dev/stdin")]
    [InlineData("/proc/self/fd/0")]
    public async Task Only_absolute_local_paths_are_opened(string path)
    {
        await using var server = await InMemoryServer.StartAsync();

        var result = await server.CallAsync("analyze_ef_log", "logPath", path);

        result.IsError.ShouldBe(true);
        Text(result).ShouldContain("absolute path of a local file");
    }

    [Fact]
    public async Task Links_are_followed_only_to_local_files()
    {
        var folder = Directory.CreateTempSubdirectory("ef-sql-guard-");
        try
        {
            var local = Path.Combine(folder.FullName, "local.log");
            var remote = Path.Combine(folder.FullName, "remote");
            try
            {
                File.CreateSymbolicLink(local, SampleLog);
                Directory.CreateSymbolicLink(remote, OperatingSystem.IsWindows() ? @"\\server.invalid\share" : "/proc/self");
            }
            catch (IOException e)
            {
                Assert.Skip($"This account cannot create symbolic links: {e.Message}");
            }

            await using var server = await InMemoryServer.StartAsync();

            (await server.CallAsync("analyze_ef_log", "logPath", local)).IsError.ShouldNotBe(true);
            var refused = await server.CallAsync("analyze_ef_log", "logPath", Path.Combine(remote, "status"));
            refused.IsError.ShouldBe(true);
            Text(refused).ShouldContain("absolute path of a local file");
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task A_named_pipe_does_not_block_the_server()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Windows has no named pipes in the file system.");
        var ct = TestContext.Current.CancellationToken;
        var path = Path.Combine(Path.GetTempPath(), $"ef-sql-guard-{Guid.NewGuid():N}");
        using (var mkfifo = System.Diagnostics.Process.Start("mkfifo", [path]))
        {
            await mkfifo.WaitForExitAsync(ct);
            mkfifo.ExitCode.ShouldBe(0);
        }

        try
        {
            await using var server = await InMemoryServer.StartAsync();
            var result = await server.CallAsync("analyze_ef_log", "logPath", path).AsTask().WaitAsync(TimeSpan.FromSeconds(30), ct);
            Text(result).ShouldContain("\"commandCount\":0");
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task A_missing_file_is_a_tool_error_the_agent_can_read()
    {
        await using var server = await InMemoryServer.StartAsync();

        var result = await server.CallAsync("analyze_ef_log", "logPath", SampleLog + ".missing");

        result.IsError.ShouldBe(true);
        Text(result).ShouldContain("could not be opened");
    }

    [Fact]
    public async Task Exactly_one_source_is_required()
    {
        await using var server = await InMemoryServer.StartAsync();

        var result = await server.CallAsync("analyze_ef_log", "logText", " ");

        result.IsError.ShouldBe(true);
        Text(result).ShouldContain("either logPath or logText");
    }

    [Fact]
    public async Task An_oversized_log_is_refused()
    {
        await using var server = await InMemoryServer.StartAsync(new EfSqlGuardOptions { MaxLogCharacters = 100 });

        var result = await server.CallAsync("analyze_ef_log", "logPath", SampleLog);

        result.IsError.ShouldBe(true);
        Text(result).ShouldContain("limit");
    }
}
