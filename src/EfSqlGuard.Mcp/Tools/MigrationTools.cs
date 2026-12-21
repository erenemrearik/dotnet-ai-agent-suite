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
        OpenWorld = false)]
    [Description("Audit T-SQL offline for risky drops, NOT NULL adds, type changes, "
        + "offline indexes, unindexed foreign keys and unbatched updates. Never runs SQL. JSON includes "
        + "isSafeForZeroDowntime, findings (ruleId, severity, lineNumber, message, safeAlternative) "
        + "and truncated. For SELECT plans use analyze_ef_query.")]
    public MigrationAuditResult AuditEfMigration(
        [Description("dotnet ef migrations script output (default max 2,000,000 characters).")] string migrationSql)
    {
        ToolInput.Require(migrationSql, nameof(migrationSql), options.MaxSqlCharacters);
        return analyzer.Audit(migrationSql);
    }
}
