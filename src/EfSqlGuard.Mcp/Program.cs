using EfSqlGuard.Mcp;
using EfSqlGuard.Mcp.Cli;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

// "audit <script.sql>" checks one script and exits, for CI. Without it this is the MCP server.
if (args is ["audit", .. var auditArgs])
{
    return await AuditCommand.RunAsync(auditArgs, Console.Out, Console.Error).ConfigureAwait(false);
}

// MCP clients start the server in the user's project folder. Rooting content at the server's
// own folder keeps that project's appsettings.json out of the server's configuration.
var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings
{
    Args = args,
    ContentRootPath = AppContext.BaseDirectory,
});

// stdout carries the MCP protocol; every log line must go to stderr.
builder.Logging.AddConsole(console => console.LogToStandardErrorThreshold = LogLevel.Trace);

builder.Services.AddEfSqlGuard(EfSqlGuardOptions.FromEnvironment());
builder.Services.AddEfSqlGuardMcpServer().WithStdioServerTransport();

await builder.Build().RunAsync().ConfigureAwait(false);
return 0;
