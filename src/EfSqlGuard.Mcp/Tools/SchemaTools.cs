using System.ComponentModel;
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
    [Description("Reads indexes, approximate row counts and foreign keys of up to 5 tables from the "
        + "catalog, without reading table data. Shows whether each foreign key has a supporting index.")]
    public Task<SchemaSummary> InspectSchemaSafeAsync(
        [Description("Table names such as \"dbo.Orders\"; \"Orders\" matches every schema.")] string[] tableNames,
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
