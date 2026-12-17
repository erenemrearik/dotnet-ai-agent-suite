using System.IO.Pipelines;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace EfSqlGuard.Mcp.Tests;

/// <summary>The real server wiring over in-memory pipes, with an MCP client connected to it.</summary>
internal sealed class InMemoryServer : IAsyncDisposable
{
    private readonly IHost _host;

    private InMemoryServer(IHost host, McpClient client)
    {
        _host = host;
        Client = client;
    }

    public McpClient Client { get; }

    public static async Task<InMemoryServer> StartAsync(
        EfSqlGuardOptions? options = null,
        Action<IServiceCollection>? overrides = null)
    {
        var clientToServer = new Pipe();
        var serverToClient = new Pipe();

        var builder = Host.CreateEmptyApplicationBuilder(settings: null);
        builder.Services.AddEfSqlGuard(options ?? new EfSqlGuardOptions());
        overrides?.Invoke(builder.Services);
        builder.Services.AddEfSqlGuardMcpServer()
            .WithStreamServerTransport(clientToServer.Reader.AsStream(), serverToClient.Writer.AsStream());

        var host = builder.Build();
        await host.StartAsync(TestContext.Current.CancellationToken);

        // The client writes where the server reads, and reads where the server writes.
        var client = await McpClient.CreateAsync(
            new StreamClientTransport(clientToServer.Writer.AsStream(), serverToClient.Reader.AsStream()),
            cancellationToken: TestContext.Current.CancellationToken);
        return new InMemoryServer(host, client);
    }

    public ValueTask<CallToolResult> CallAsync(string tool, string argument, object? value) =>
        Client.CallToolAsync(
            tool,
            new Dictionary<string, object?> { [argument] = value },
            cancellationToken: TestContext.Current.CancellationToken);

    public async ValueTask DisposeAsync()
    {
        await Client.DisposeAsync();
        await _host.StopAsync();
        _host.Dispose();
    }
}
