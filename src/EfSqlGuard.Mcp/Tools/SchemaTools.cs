using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using ModelContextProtocol;
using ModelContextProtocol.Server;
using SqlAnalysis.Core.Models;
using SqlAnalysis.Core.Schema;

namespace EfSqlGuard.Mcp.Tools;

[McpServerToolType]
public sealed class SchemaTools(ISchemaInspector inspector, EfSqlGuardOptions options)
{
    [McpServerTool(
        Name = "inspect_schema_safe",
        Title = "Inspect table indexes and keys",
        ReadOnly = true,
        Idempotent = true,
        OpenWorld = false)]
    [Description("Check existing indexes before acting on analyze_ef_query suggestions. "
        + "Reads only SQL Server catalog metadata. JSON "
        + "reports tables with approximate row counts, indexes and foreign key index coverage, notFound "
        + "for missing or hidden names, and truncated.")]
    public Task<SchemaSummary> InspectSchemaSafeAsync(
        [Description("1-5 names. dbo.Orders targets one schema. Orders searches all.")]
        [MinLength(1), MaxLength(5)] string[] tableNames,
        CancellationToken cancellationToken)
    {
        if (tableNames is null)
        {
            throw new McpException("tableNames is missing.");
        }

        return DatabaseCall.RunAsync(
            () => inspector.InspectAsync(tableNames, cancellationToken),
            options.ConnectionString,
            "SQL Server could not read the table metadata");
    }
}
