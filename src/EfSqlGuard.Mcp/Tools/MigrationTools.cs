using System.ComponentModel;
using ModelContextProtocol.Server;
using SqlAnalysis.Core.Models;
using SqlAnalysis.Core.ScriptDom;

namespace EfSqlGuard.Mcp.Tools;

[McpServerToolType]
public sealed class MigrationTools(IMigrationSafetyAnalyzer analyzer, EfSqlGuardOptions options)
{
    [McpServerTool(
        Name = "audit_ef_migration",
        Title = "Audit EF Core migration",
        ReadOnly = true,
        Idempotent = true,
        OpenWorld = false,
        UseStructuredContent = true)]
    [Description("Checks a migration T-SQL script (e.g. 'dotnet ef migrations script' output) for statements "
        + "unsafe on a live database: NOT NULL adds, drops, type changes, offline indexes, unindexed foreign "
        + "keys, unbatched updates. Parses only; never runs SQL.")]
    public MigrationAuditResult AuditEfMigration(
        [Description("The migration script text.")] string migrationSql)
    {
        ToolInput.Require(migrationSql, nameof(migrationSql), options.MaxSqlCharacters);
        return analyzer.Audit(migrationSql);
    }
}
