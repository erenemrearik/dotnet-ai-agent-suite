using System.Collections.Concurrent;
using ModelContextProtocol.Client;

namespace EfSqlGuard.Mcp.Tests;

/// <summary>Runs the built server as a real child process over stdio, the way MCP clients do.</summary>
public sealed class StdioProcessTests
{
    [Fact]
    public async Task Server_speaks_only_json_rpc_on_stdout_and_logs_to_stderr()
    {
        var stderr = new ConcurrentQueue<string>();
        var transport = new StdioClientTransport(new StdioClientTransportOptions
        {
            Name = "ef-sql-guard",
            Command = "dotnet",
            Arguments = [Path.Combine(AppContext.BaseDirectory, "EfSqlGuard.Mcp.dll")],
            EnvironmentVariables = new Dictionary<string, string?>
            {
                [EfSqlGuardOptions.ConnectionVariable] = string.Empty,
                // Verbose logging: any log line on stdout would corrupt the protocol and fail the test.
                ["Logging__LogLevel__Default"] = "Debug",
            },
            StandardErrorLines = stderr.Enqueue,
        });

        await using var client = await McpClient.CreateAsync(
            transport, cancellationToken: TestContext.Current.CancellationToken);

        client.ServerInfo.ShouldNotBeNull().Name.ShouldBe(EfSqlGuardServer.Name);
        var tools = await client.ListToolsAsync(cancellationToken: TestContext.Current.CancellationToken);
        tools.Count.ShouldBe(2);

        var result = await client.CallToolAsync(
            "audit_ef_migration",
            new Dictionary<string, object?> { ["migrationSql"] = "CREATE TABLE [Blogs] ([Id] int NOT NULL);" },
            cancellationToken: TestContext.Current.CancellationToken);

        result.IsError.ShouldNotBe(true);
        stderr.ShouldNotBeEmpty();
    }

    [Fact]
    public async Task Server_ignores_the_configuration_files_of_the_folder_it_is_started_in()
    {
        // MCP clients start the server inside the user's project; its settings are not ours.
        var projectFolder = Directory.CreateTempSubdirectory("ef-sql-guard-");
        try
        {
            await File.WriteAllTextAsync(
                Path.Combine(projectFolder.FullName, "appsettings.json"),
                "{ this is not json",
                TestContext.Current.CancellationToken);

            var transport = new StdioClientTransport(new StdioClientTransportOptions
            {
                Command = "dotnet",
                Arguments = [Path.Combine(AppContext.BaseDirectory, "EfSqlGuard.Mcp.dll")],
                WorkingDirectory = projectFolder.FullName,
            });

            await using var client = await McpClient.CreateAsync(
                transport, cancellationToken: TestContext.Current.CancellationToken);

            var tools = await client.ListToolsAsync(cancellationToken: TestContext.Current.CancellationToken);
            tools.Count.ShouldBe(2);
        }
        finally
        {
            projectFolder.Delete(recursive: true);
        }
    }
}
