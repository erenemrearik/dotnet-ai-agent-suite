using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using EfSqlGuard.Mcp.Tools;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using SqlAnalysis.Core.CommandLog;
using SqlAnalysis.Core.ExecutionPlan;
using SqlAnalysis.Core.Schema;
using SqlAnalysis.Core.ScriptDom;

namespace EfSqlGuard.Mcp;

/// <summary>Service registration shared by <c>Program</c> and the tests, so both run the same server.</summary>
public static class EfSqlGuardServer
{
    public const string Name = "ef-sql-guard";

    /// <summary>MCP defaults plus enums as names, so results read "High" instead of 2.</summary>
    public static JsonSerializerOptions JsonOptions { get; } = CreateJsonOptions();

    public static IServiceCollection AddEfSqlGuard(this IServiceCollection services, EfSqlGuardOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        services.AddSingleton(options);
        // A factory, not the type: DI would pick the IEnumerable<IMigrationRule> constructor with
        // an empty rule list and report every script as safe.
        services.AddSingleton<IMigrationSafetyAnalyzer>(_ => new MigrationSafetyAnalyzer());
        services.AddSingleton<IEfLogAnalyzer, EfLogAnalyzer>();
        services.AddSingleton<IShowPlanSummarizer, ShowPlanSummarizer>();
        services.AddSingleton<IShowPlanXmlFetcher, ConfiguredShowPlanFetcher>();
        services.AddSingleton<ISchemaInspector, ConfiguredSchemaInspector>();
        services.AddSingleton<IMigrationDatabaseReader, ConfiguredMigrationDatabaseReader>();
        services.AddSingleton<MigrationAuditor>();
        return services;
    }

    public static IMcpServerBuilder AddEfSqlGuardMcpServer(this IServiceCollection services) =>
        services
            .AddMcpServer(server =>
            {
                server.ServerInfo = new Implementation
                {
                    Name = Name,
                    Title = "EF SQL Guard",
                    Version = typeof(EfSqlGuardServer).Assembly
                        .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "0.0.0",
                };
            })
            .WithTools<MigrationTools>(JsonOptions)
            .WithTools<EfQueryTools>(JsonOptions)
            .WithTools<SchemaTools>(JsonOptions)
            .WithTools<LogTools>(JsonOptions);

    private static JsonSerializerOptions CreateJsonOptions()
    {
        var options = new JsonSerializerOptions(McpJsonUtilities.DefaultOptions);
        options.Converters.Add(new JsonStringEnumConverter());
        options.MakeReadOnly();
        return options;
    }
}
